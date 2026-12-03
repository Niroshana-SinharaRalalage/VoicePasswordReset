using VoicePasswordReset.Application.Interfaces;
using VoicePasswordReset.Application.Models;
using VoicePasswordReset.Application.StateMachine;

namespace VoicePasswordReset.Application.Services;

public class RecoveryOrchestrator
{
    private static readonly object SessionLocksSync = new();
    private static readonly Dictionary<Guid, SessionLockEntry> SessionLocks = new();

    private readonly IRecoverySessionStore _sessionStore;
    private readonly IIdentityVerificationService _identityService;
    private readonly IPasswordResetService _passwordResetService;
    private readonly ITicketService _ticketService;

    public RecoveryOrchestrator(
        IRecoverySessionStore sessionStore,
        IIdentityVerificationService identityService,
        IPasswordResetService passwordResetService, 
        ITicketService ticketService)
    {
        _sessionStore = sessionStore;
        _identityService = identityService;
        _passwordResetService = passwordResetService;
        _ticketService = ticketService;
    }

    public async Task<Guid> StartRecoveryAsync(
        string accountId,
        CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;

        var session = new RecoverySession
        {
            Id = Guid.NewGuid(),
            AccountId = accountId,            
            CreatedAtUtc = now,
            ExpiresAtUtc = now.Add(RecoverySession.VerificationWindow)
        };

        await _sessionStore.CreateAsync(
            session,
            cancellationToken);

        try
        {
            await _identityService.SendVerificationCodeAsync(
                accountId,
                session.Id,
                cancellationToken);
        }
        catch (Exception deliveryException)
        {
            try
            {
                if (!session.TryTransitionTo(RecoveryState.Cancelled))
                {
                    throw new InvalidOperationException(
                        "Could not cancel the recovery session after code delivery failed.");
                }

                await _sessionStore.UpdateAsync(
                    session,
                    CancellationToken.None);
            }
            catch (Exception cleanupException)
            {
                throw new VerificationCodeDeliveryException(
                    session.Id,
                    new AggregateException(
                        "Verification-code delivery and session cancellation both failed.",
                        deliveryException,
                        cleanupException));
            }

            if (deliveryException is OperationCanceledException &&
                cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new VerificationCodeDeliveryException(
                session.Id,
                deliveryException);
        }

        return session.Id;
    }

    public async Task<VerificationResult> VerifyCodeAsync(
        Guid sessionId,
        string code,
        CancellationToken cancellationToken = default)
    {
        using var sessionLock = await AcquireSessionLockAsync(
            sessionId,
            cancellationToken);

        var session = await _sessionStore.GetAsync(
            sessionId,
            cancellationToken);

        if (session is null ||
            session.State != RecoveryState.VerificationPending)
        {
            return VerificationResult.NotFound;
        }

        var result = await _identityService.ValidateVerificationCodeAsync(
            session.AccountId,
            session.Id,
            code,
            cancellationToken);

        switch (result)
        {
            case VerificationResult.Verified:
                if (!session.TryTransitionTo(RecoveryState.VerificationSucceeded))
                {
                    throw new InvalidOperationException(
                        "Invalid recovery state transition.");
                }
                await _sessionStore.UpdateAsync(session, cancellationToken);
                break;

            case VerificationResult.Exhausted:
                if (!session.TryTransitionTo(RecoveryState.VerificationExhausted))
                {
                    throw new InvalidOperationException(
                        "Invalid recovery state transition.");
                }
                await _sessionStore.UpdateAsync(session, cancellationToken);
                break;

            case VerificationResult.Expired:
                if (!session.TryTransitionTo(RecoveryState.Expired))
                {
                    throw new InvalidOperationException(
                        "Invalid recovery state transition.");
                }
                await _sessionStore.UpdateAsync(session, cancellationToken);
                break;
        }

        return result;
    }

    public async Task<bool> RequestResetLinkAsync(
        Guid sessionId,
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        if (operationId == Guid.Empty)
            return false;

        using var sessionLock = await AcquireSessionLockAsync(
            sessionId,
            cancellationToken);

        var session = await _sessionStore.GetAsync(
            sessionId,
            cancellationToken);

        if (session is null)
            return false;

        // A verified session must request its reset link
        // within the original verification window.
        if (session.State == RecoveryState.VerificationSucceeded &&
            session.IsExpired)
        {
            if (!session.TryTransitionTo(RecoveryState.Expired))
            {
                throw new InvalidOperationException(
                    "Invalid transition to Expired.");
            }

            await _sessionStore.UpdateAsync(
                session,
                cancellationToken);

            return false;
        }

        // Permit a retry after the link was already issued.
        if (session.State != RecoveryState.VerificationSucceeded &&
            session.State != RecoveryState.ResetLinkIssued)
        {
            return false;
        }

        // Bind this session to its original logical operation.
        if (session.ResetLinkOperationId is Guid existingOperationId)
        {
            if (existingOperationId != operationId)
                return false;
        }
        else
        {
            session.ResetLinkOperationId = operationId;

            // Persist before calling the external service.
            await _sessionStore.UpdateAsync(
                session,
                cancellationToken);
        }

        await _passwordResetService.IssueResetLinkAsync(
            session.AccountId,
            session.Id,
            operationId,
            cancellationToken);

        if (session.State == RecoveryState.VerificationSucceeded)
        {
            if (!session.TryTransitionTo(RecoveryState.ResetLinkIssued))
                return false;

            await _sessionStore.UpdateAsync(
                session,
                cancellationToken);
        }

        return true;
    }

    public async Task<ResetCompletionResult> CompletePasswordResetAsync(
        string token,
        string newPassword,
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        var result = await _passwordResetService.CompleteResetAsync(
            token,
            newPassword,
            operationId,
            cancellationToken);    

        if (result.Status is ResetCompletionStatus.Completed
            or ResetCompletionStatus.AlreadyCompleted)
        {
            await RecordSuccessfulResetAsync(
                result,
                cancellationToken);
        }

        return result;
    }

    public async Task<bool?> IsPasswordResetCompletedAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        var session = await _sessionStore.GetAsync(sessionId, cancellationToken);
        if (session is null)
        {
            return null;
        }

        return await _passwordResetService.IsResetCompletedForSessionAsync(
            sessionId,
            cancellationToken);
    }

    public async Task<TicketResult?> EscalateAsync(
        Guid sessionId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        using var sessionLock = await AcquireSessionLockAsync(
            sessionId,
            cancellationToken);

        var session = await _sessionStore.GetAsync(
            sessionId,
            cancellationToken);

        if (session is null)
        {
            return null;
        }

        if (session.State == RecoveryState.PasswordResetCompleted ||
            session.State == RecoveryState.TicketCompleted)
        {
            return null;
        }

        var alreadyEscalated = session.State == RecoveryState.Escalated;
        if (!alreadyEscalated &&
            !RecoveryStateTransitions.CanTransition(
                session.State,
                RecoveryState.Escalated))
        {
            return null;
        }

        var ticket = await _ticketService.CreateOrUpdateAsync(
            session.Id,
            session.AccountId,
            "Escalated",
            null,
            reason,
            cancellationToken);

        if (alreadyEscalated)
        {
            return ticket;
        }

        if (!session.TryTransitionTo(RecoveryState.Escalated))
        {
            throw new InvalidOperationException(
                "Invalid recovery state transition.");
        }

        await _sessionStore.UpdateAsync(session, cancellationToken);

        return ticket;
    }

    
    private async Task<TicketResult> RecordSuccessfulResetAsync(
        ResetCompletionResult result,
        CancellationToken cancellationToken)
    {
        if (result.RecoverySessionId is not Guid sessionId ||
            sessionId == Guid.Empty ||
            result.ReceiptId is not Guid receiptId ||
            receiptId == Guid.Empty)
        {
            throw new InvalidOperationException(
                "A successful password reset must include a recovery session ID and receipt.");
        }

        using var sessionLock = await AcquireSessionLockAsync(
            sessionId,
            cancellationToken);

        var session = await _sessionStore.GetAsync(
            sessionId,
            cancellationToken);

        if (session is null)
        {
            throw new InvalidOperationException(
                "The recovery session for the successful password reset was not found.");
        }

        // Step 1: Move ResetLinkIssued to PasswordResetPending.
        if (session.State == RecoveryState.ResetLinkIssued)
        {
            if (!session.TryTransitionTo(
                RecoveryState.PasswordResetPending))
            {
                throw new InvalidOperationException(
                    "Invalid transition to PasswordResetPending.");
            }

            await _sessionStore.UpdateAsync(
                session,
                cancellationToken);
        }

        // Step 2: Record the authoritative successful reset.
        if (session.State == RecoveryState.PasswordResetPending ||
            session.State == RecoveryState.Escalated)
        {
            if (!session.TryTransitionTo(
                RecoveryState.PasswordResetCompleted))
            {
                throw new InvalidOperationException(
                    "Invalid transition to PasswordResetCompleted.");
            }

            await _sessionStore.UpdateAsync(
                session,
                cancellationToken);
        }
        else if (session.State != RecoveryState.PasswordResetCompleted &&
                session.State != RecoveryState.TicketCompleted)
        {
            throw new InvalidOperationException(
                $"Cannot record successful reset from state {session.State}.");
        }

        // Step 3: Create or update the ticket using the authoritative receipt.
        var ticket = await _ticketService.CreateOrUpdateAsync(
            session.Id,
            session.AccountId,
            "PasswordResetCompleted",
            receiptId,
            null,
            cancellationToken);

        if (ticket is null ||
            ticket.TicketId == Guid.Empty ||
            !string.Equals(
                ticket.Status,
                "Completed",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "The ticket service did not confirm completion.");
        }

        // Step 4: Complete the ticket workflow.
        if (session.State == RecoveryState.PasswordResetCompleted)
        {
            if (!session.TryTransitionTo(RecoveryState.TicketCompleted))
            {
                throw new InvalidOperationException(
                    "Invalid transition to TicketCompleted.");
            }

            await _sessionStore.UpdateAsync(
                session,
                cancellationToken);
        }

        return ticket;
    }


    public async Task<ResetCompletionResult> ReconcileResetAsync(
        string token,
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        var result = await _passwordResetService.GetResetStatusAsync(
            token,
            operationId,
            cancellationToken);

        if (result.Status is ResetCompletionStatus.Completed
            or ResetCompletionStatus.AlreadyCompleted)
        {
            await RecordSuccessfulResetAsync(
                result,
                cancellationToken);
        }

        return result;
    }

    private static async Task<IDisposable> AcquireSessionLockAsync(
        Guid sessionId,
        CancellationToken cancellationToken)
    {
        SessionLockEntry entry;

        lock (SessionLocksSync)
        {
            if (!SessionLocks.TryGetValue(sessionId, out entry!))
            {
                entry = new SessionLockEntry();
                SessionLocks.Add(sessionId, entry);
            }

            entry.ReferenceCount++;
        }

        try
        {
            await entry.Semaphore.WaitAsync(cancellationToken);
        }
        catch
        {
            ReleaseSessionLockReference(sessionId, entry);
            throw;
        }

        return new SessionLockLease(sessionId, entry);
    }

    private static void ReleaseSessionLock(
        Guid sessionId,
        SessionLockEntry entry)
    {
        entry.Semaphore.Release();
        ReleaseSessionLockReference(sessionId, entry);
    }

    private static void ReleaseSessionLockReference(
        Guid sessionId,
        SessionLockEntry entry)
    {
        var disposeSemaphore = false;

        lock (SessionLocksSync)
        {
            entry.ReferenceCount--;

            if (entry.ReferenceCount == 0 &&
                SessionLocks.TryGetValue(sessionId, out var current) &&
                ReferenceEquals(current, entry))
            {
                SessionLocks.Remove(sessionId);
                disposeSemaphore = true;
            }
        }

        if (disposeSemaphore)
        {
            entry.Semaphore.Dispose();
        }
    }

    private sealed class SessionLockEntry
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);

        // Includes the holder and all callers waiting to enter.
        public int ReferenceCount { get; set; }
    }

    private sealed class SessionLockLease(
        Guid sessionId,
        SessionLockEntry entry) : IDisposable
    {
        private SessionLockEntry? _entry = entry;

        public void Dispose()
        {
            var heldEntry = Interlocked.Exchange(ref _entry, null);
            if (heldEntry is not null)
            {
                ReleaseSessionLock(sessionId, heldEntry);
            }
        }
    }
}

public sealed class VerificationCodeDeliveryException(
    Guid sessionId,
    Exception innerException)
    : Exception("Verification-code delivery failed.", innerException)
{
    public Guid SessionId { get; } = sessionId;
}