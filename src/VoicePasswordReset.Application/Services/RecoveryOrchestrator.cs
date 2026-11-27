using VoicePasswordReset.Application.Interfaces;
using VoicePasswordReset.Application.Models;
using VoicePasswordReset.Application.StateMachine;

namespace VoicePasswordReset.Application.Services;

public class RecoveryOrchestrator
{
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
            ExpiresAtUtc = now.AddSeconds(120)
        };

        await _sessionStore.CreateAsync(
            session,
            cancellationToken);

        await _identityService.SendVerificationCodeAsync(
            accountId,
            session.Id,
            cancellationToken);

        return session.Id;
    }

    public async Task<VerificationResult> VerifyCodeAsync(
        Guid sessionId,
        string code,
        CancellationToken cancellationToken = default)
    {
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

        var session = await _sessionStore.GetAsync(
            sessionId,
            cancellationToken);

        if (session is null)
            return false;

        // A verified session must request its reset link
        // within the original 120-second verification window.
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

    public async Task<TicketResult?> EscalateAsync(
        Guid sessionId,
        string reason,
        CancellationToken cancellationToken = default)
    {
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

        var ticket = await _ticketService.CreateOrUpdateAsync(
            session.Id,
            session.AccountId,
            "Escalated",
            null,
            reason,
            cancellationToken);

        if (!session.TryTransitionTo(RecoveryState.Escalated))
        {
            throw new InvalidOperationException(
                "Invalid recovery state transition.");
        }

        await _sessionStore.UpdateAsync(session, cancellationToken);

        return ticket;
    }

    
    private async Task<TicketResult?> RecordSuccessfulResetAsync(
        ResetCompletionResult result,
        CancellationToken cancellationToken)
    {
        if (result.RecoverySessionId is not Guid sessionId ||
            result.ReceiptId is not Guid receiptId)
        {
            return null;
        }

        var session = await _sessionStore.GetAsync(
            sessionId,
            cancellationToken);

        if (session is null)
        {
            return null;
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
}   