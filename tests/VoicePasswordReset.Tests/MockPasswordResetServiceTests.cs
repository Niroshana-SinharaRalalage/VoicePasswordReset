using Microsoft.Extensions.Configuration;
using VoicePasswordReset.Application.Interfaces;
using VoicePasswordReset.Application.Models;
using VoicePasswordReset.Application.Services;
using VoicePasswordReset.Application.StateMachine;
using VoicePasswordReset.Infrastructure.MockPasswordReset;
using VoicePasswordReset.Infrastructure.MockTicketing;
using VoicePasswordReset.Infrastructure.Persistence;

namespace VoicePasswordReset.Tests;

public class MockPasswordResetServiceTests
{
    private const string ValidPassword = "ValidPass123!";
    private const string DifferentValidPassword = "DifferentPass456!";

    [Fact]
    public async Task CompleteResetAsync_SameOperationAndPassword_ReturnsOriginalSuccessfulResult()
    {
        var fixture = await CreateFixtureAsync();

        var original = await fixture.Service.CompleteResetAsync(
            fixture.Token,
            ValidPassword,
            fixture.OperationId);
        var replay = await fixture.Service.CompleteResetAsync(
            fixture.Token,
            ValidPassword,
            fixture.OperationId);

        Assert.Equal(ResetCompletionStatus.Completed, original.Status);
        Assert.Equal(original, replay);
        Assert.NotEqual(Guid.Empty, original.ReceiptId);
        Assert.Equal(fixture.SessionId, original.RecoverySessionId);
    }

    [Fact]
    public async Task CompleteResetAsync_SameOperationDifferentPassword_ReturnsConflictAndPreservesOriginalResult()
    {
        var fixture = await CreateFixtureAsync();

        var original = await fixture.Service.CompleteResetAsync(
            fixture.Token,
            ValidPassword,
            fixture.OperationId);
        var conflict = await fixture.Service.CompleteResetAsync(
            fixture.Token,
            DifferentValidPassword,
            fixture.OperationId);
        var replay = await fixture.Service.CompleteResetAsync(
            fixture.Token,
            ValidPassword,
            fixture.OperationId);

        Assert.Equal(ResetCompletionStatus.Completed, original.Status);
        Assert.Equal(ResetCompletionStatus.IdempotencyConflict, conflict.Status);
        Assert.Equal(original, replay);
    }

    [Fact]
    public async Task CompleteResetAsync_DifferentOperationAfterConsumption_ReturnsTokenUsed()
    {
        var fixture = await CreateFixtureAsync();

        var original = await fixture.Service.CompleteResetAsync(
            fixture.Token,
            ValidPassword,
            fixture.OperationId);
        var replay = await fixture.Service.CompleteResetAsync(
            fixture.Token,
            ValidPassword,
            Guid.NewGuid());

        Assert.Equal(ResetCompletionStatus.Completed, original.Status);
        Assert.Equal(ResetCompletionStatus.TokenUsed, replay.Status);
        Assert.NotEqual(Guid.Empty, original.ReceiptId);
        Assert.Equal(fixture.SessionId, original.RecoverySessionId);
    }

    [Fact]
    public async Task CompleteResetAsync_ConcurrentSameOperation_ReturnsSameSuccessfulResultAndReceipt()
    {
        var fixture = await CreateFixtureAsync();
        var ready = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var start = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var readyCount = 0;

        var tasks = Enumerable.Range(0, 2)
            .Select(_ => Task.Run(async () =>
            {
                if (Interlocked.Increment(ref readyCount) == 2)
                {
                    ready.SetResult(true);
                }

                await start.Task;
                return await fixture.Service.CompleteResetAsync(
                    fixture.Token,
                    ValidPassword,
                    fixture.OperationId);
            }))
            .ToArray();

        await ready.Task;
        start.SetResult(true);
        var results = await Task.WhenAll(tasks);

        Assert.All(
            results,
            result => Assert.Equal(ResetCompletionStatus.Completed, result.Status));
        Assert.All(results, result => Assert.Equal(results[0].ReceiptId, result.ReceiptId));
        Assert.All(
            results,
            result => Assert.Equal(fixture.SessionId, result.RecoverySessionId));
        Assert.NotEqual(Guid.Empty, results[0].ReceiptId);
    }

    [Fact]
    public async Task CompleteResetAsync_ConcurrentDifferentOperations_AllowsOnlyOneSuccessfulConsumption()
    {
        var fixture = await CreateFixtureAsync();
        var ready = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var start = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var readyCount = 0;

        var tasks = new[]
        {
            Guid.NewGuid(),
            Guid.NewGuid()
        }
        .Select(operationId => Task.Run(async () =>
        {
            if (Interlocked.Increment(ref readyCount) == 2)
            {
                ready.SetResult(true);
            }

            await start.Task;
            return await fixture.Service.CompleteResetAsync(
                fixture.Token,
                ValidPassword,
                operationId);
        }))
        .ToArray();

        await ready.Task;
        start.SetResult(true);
        var results = await Task.WhenAll(tasks);

        Assert.Single(
            results,
            result => result.Status == ResetCompletionStatus.Completed);
        Assert.Single(
            results,
            result => result.Status == ResetCompletionStatus.TokenUsed);

        var successfulResult = results.Single(
            result => result.Status == ResetCompletionStatus.Completed);
        Assert.NotEqual(Guid.Empty, successfulResult.ReceiptId);
        Assert.Equal(fixture.SessionId, successfulResult.RecoverySessionId);
    }

    [Fact]
    public async Task CompleteResetAsync_PolicyFailureThenNewOperationCanSucceed()
    {
        var fixture = await CreateFixtureAsync();

        var policyFailure = await fixture.Service.CompleteResetAsync(
            fixture.Token,
            "weak",
            fixture.OperationId);
        var success = await fixture.Service.CompleteResetAsync(
            fixture.Token,
            ValidPassword,
            Guid.NewGuid());

        Assert.Equal(ResetCompletionStatus.PasswordPolicyFailed, policyFailure.Status);
        Assert.Equal(ResetCompletionStatus.Completed, success.Status);
        Assert.NotEqual(Guid.Empty, success.ReceiptId);
        Assert.Equal(fixture.SessionId, success.RecoverySessionId);
    }

    [Fact]
    public async Task SessionStatus_ReportsAuthoritativeCompletionBeforeWorkflowRecording()
    {
        var fixture = await CreateFixtureAsync();
        var store = await CreateResetLinkIssuedSessionStoreAsync(
            fixture.SessionId, DateTimeOffset.UtcNow);
        var orchestrator = new RecoveryOrchestrator(
            store, new UnusedIdentityVerificationService(), fixture.Service,
            new MockTicketService());

        Assert.False(await orchestrator.IsPasswordResetCompletedAsync(fixture.SessionId));
        await fixture.Service.CompleteResetAsync(
            fixture.Token, ValidPassword, fixture.OperationId);

        Assert.True(await orchestrator.IsPasswordResetCompletedAsync(fixture.SessionId));
        Assert.Equal(RecoveryState.ResetLinkIssued, (await store.GetAsync(fixture.SessionId))!.State);
        Assert.Null(await orchestrator.IsPasswordResetCompletedAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task CompleteResetAsync_ExpiredTokenWithNewOperation_ReturnsInvalidOrExpired()
    {
        var fixture = await CreateFixtureAsync();
        fixture.Clock.Advance(TimeSpan.FromMinutes(10));

        var result = await fixture.Service.CompleteResetAsync(
            fixture.Token,
            ValidPassword,
            Guid.NewGuid());

        Assert.Equal(ResetCompletionStatus.InvalidOrExpired, result.Status);
    }

    [Fact]
    public async Task CompleteResetAsync_ExpiredTokenWithRecordedOperation_ReturnsOriginalResult()
    {
        var fixture = await CreateFixtureAsync();
        var original = await fixture.Service.CompleteResetAsync(
            fixture.Token,
            ValidPassword,
            fixture.OperationId);

        fixture.Clock.Advance(TimeSpan.FromMinutes(10));
        var replay = await fixture.Service.CompleteResetAsync(
            fixture.Token,
            ValidPassword,
            fixture.OperationId);

        Assert.Equal(ResetCompletionStatus.Completed, original.Status);
        Assert.Equal(original, replay);
        Assert.NotEqual(Guid.Empty, replay.ReceiptId);
        Assert.Equal(fixture.SessionId, replay.RecoverySessionId);
    }

    [Fact]
    public async Task GetResetStatusAsync_ReturnsOriginalSuccessfulResult()
    {
        var fixture = await CreateFixtureAsync();
        var original = await fixture.Service.CompleteResetAsync(
            fixture.Token,
            ValidPassword,
            fixture.OperationId);

        var status = await fixture.Service.GetResetStatusAsync(
            fixture.Token,
            fixture.OperationId);

        Assert.Equal(ResetCompletionStatus.Completed, status.Status);
        Assert.Equal(original, status);
        Assert.NotEqual(Guid.Empty, status.ReceiptId);
        Assert.Equal(fixture.SessionId, status.RecoverySessionId);
    }

    [Fact]
    public async Task ReconcileResetAsync_ReturnsExistingResultWithoutCompletingAgain()
    {
        var fixture = await CreateFixtureAsync();
        var sessionStore = await CreateResetLinkIssuedSessionStoreAsync(
            fixture.SessionId,
            fixture.Clock.GetUtcNow());
        var countingService = new CountingPasswordResetService(fixture.Service);
        var orchestrator = new RecoveryOrchestrator(
            sessionStore,
            new UnusedIdentityVerificationService(),
            countingService,
            new MockTicketService());

        var original = await orchestrator.CompletePasswordResetAsync(
            fixture.Token,
            ValidPassword,
            fixture.OperationId);
        var reconciled = await orchestrator.ReconcileResetAsync(
            fixture.Token,
            fixture.OperationId);

        Assert.Equal(ResetCompletionStatus.Completed, original.Status);
        Assert.Equal(original, reconciled);
        Assert.Equal(1, countingService.CompleteCalls);
        Assert.Equal(1, countingService.StatusCalls);
        Assert.NotEqual(Guid.Empty, reconciled.ReceiptId);
        Assert.Equal(fixture.SessionId, reconciled.RecoverySessionId);
    }

    [Fact]
    public async Task GetResetStatusAsync_UnknownOperation_ReturnsOperationNotFound()
    {
        var fixture = await CreateFixtureAsync();

        var result = await fixture.Service.GetResetStatusAsync(
            fixture.Token,
            Guid.NewGuid());

        Assert.Equal(ResetCompletionStatus.OperationNotFound, result.Status);
    }

    [Fact]
    public async Task UnknownToken_ReturnsInvalidOrExpiredForCompletionAndStatus()
    {
        var fixture = await CreateFixtureAsync();
        var unknownToken = "unknown-reset-token";

        var completion = await fixture.Service.CompleteResetAsync(
            unknownToken,
            ValidPassword,
            fixture.OperationId);
        var status = await fixture.Service.GetResetStatusAsync(
            unknownToken,
            fixture.OperationId);

        Assert.Equal(ResetCompletionStatus.InvalidOrExpired, completion.Status);
        Assert.Equal(ResetCompletionStatus.InvalidOrExpired, status.Status);
    }

    [Fact]
    public async Task IssueResetLinkAsync_ConcurrentSameOperation_UsesSameStoredLink()
    {
        var fixture = await CreateEmptyServiceFixtureAsync();
        var ready = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var start = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var readyCount = 0;

        var tasks = Enumerable.Range(0, 4)
            .Select(_ => Task.Run(async () =>
            {
                if (Interlocked.Increment(ref readyCount) == 4)
                {
                    ready.SetResult(true);
                }

                await start.Task;
                await fixture.Service.IssueResetLinkAsync(
                    "assessment-account",
                    fixture.SessionId,
                    fixture.OperationId);

                var link = await fixture.Service.GetResetLinkAsync(fixture.SessionId);
                return link!.ResetUrl;
            }))
            .ToArray();

        await ready.Task;
        start.SetResult(true);
        var urls = await Task.WhenAll(tasks);

        Assert.All(urls, url => Assert.Equal(urls[0], url));
        Assert.StartsWith("#token=", new Uri(urls[0]).Fragment);

        var storedLink = await fixture.Service.GetResetLinkAsync(fixture.SessionId);
        Assert.NotNull(storedLink);
        Assert.Equal(fixture.Clock.GetUtcNow(), storedLink.SentAtUtc);
        Assert.Equal(
            fixture.Clock.GetUtcNow().AddMinutes(10),
            storedLink.ExpiresAtUtc);
    }

    [Fact]
    public async Task IssueResetLinkAsync_SameSessionAndOperationWithDifferentAccount_RejectsAndPreservesOriginalLink()
    {
        var fixture = await CreateEmptyServiceFixtureAsync();
        await fixture.Service.IssueResetLinkAsync(
            "account-A",
            fixture.SessionId,
            fixture.OperationId);
        var originalLink = await fixture.Service.GetResetLinkAsync(fixture.SessionId);

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await fixture.Service.IssueResetLinkAsync(
                "account-B",
                fixture.SessionId,
                fixture.OperationId));
        var storedLink = await fixture.Service.GetResetLinkAsync(fixture.SessionId);

        Assert.Equal("account-A", storedLink!.AccountId);
        Assert.Equal(originalLink, storedLink);
    }

    [Fact]
    public async Task IssueResetLinkAsync_ConcurrentDifferentOperations_PreservesConflict()
    {
        var fixture = await CreateEmptyServiceFixtureAsync();
        var operationIds = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var ready = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var start = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var readyCount = 0;

        var tasks = operationIds
            .Select(operationId => Task.Run(async () =>
            {
                if (Interlocked.Increment(ref readyCount) == operationIds.Length)
                {
                    ready.SetResult(true);
                }

                await start.Task;
                try
                {
                    await fixture.Service.IssueResetLinkAsync(
                        "assessment-account",
                        fixture.SessionId,
                        operationId);
                    return (OperationId: operationId, Conflict: false);
                }
                catch (InvalidOperationException)
                {
                    return (OperationId: operationId, Conflict: true);
                }
            }))
            .ToArray();

        await ready.Task;
        start.SetResult(true);
        var outcomes = await Task.WhenAll(tasks);

        var winner = Assert.Single(outcomes, outcome => !outcome.Conflict);
        var loser = Assert.Single(outcomes, outcome => outcome.Conflict);
        var storedLink = await fixture.Service.GetResetLinkAsync(fixture.SessionId);

        Assert.NotNull(storedLink);
        await fixture.Service.IssueResetLinkAsync(
            "assessment-account",
            fixture.SessionId,
            winner.OperationId);
        var replayedLink = await fixture.Service.GetResetLinkAsync(fixture.SessionId);

        Assert.Equal(storedLink.ResetUrl, replayedLink!.ResetUrl);
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await fixture.Service.IssueResetLinkAsync(
                "assessment-account",
                fixture.SessionId,
                loser.OperationId));
    }

    private static async Task<ResetFixture> CreateFixtureAsync()
    {
        var fixture = await CreateEmptyServiceFixtureAsync();
        await fixture.Service.IssueResetLinkAsync(
            "assessment-account",
            fixture.SessionId,
            Guid.NewGuid());

        var link = await fixture.Service.GetResetLinkAsync(fixture.SessionId);
        Assert.NotNull(link);

        const string tokenPrefix = "#token=";
        var fragment = new Uri(link.ResetUrl).Fragment;
        Assert.StartsWith(tokenPrefix, fragment);
        var token = Uri.UnescapeDataString(fragment[tokenPrefix.Length..]);

        return fixture with { Token = token };
    }

    private static Task<ResetFixture> CreateEmptyServiceFixtureAsync()
    {
        var clock = new FakeTimeProvider(
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var service = new MockPasswordResetService(
            new ConfigurationBuilder().Build(),
            clock);

        return Task.FromResult(new ResetFixture(
            service,
            clock,
            Guid.NewGuid(),
            Guid.NewGuid(),
            string.Empty));
    }

    private static async Task<InMemoryRecoverySessionStore>
        CreateResetLinkIssuedSessionStoreAsync(
            Guid sessionId,
            DateTimeOffset now)
    {
        var store = new InMemoryRecoverySessionStore();
        var session = new RecoverySession
        {
            Id = sessionId,
            AccountId = "assessment-account",
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddMinutes(2)
        };

        Assert.True(session.TryTransitionTo(RecoveryState.VerificationSucceeded));
        Assert.True(session.TryTransitionTo(RecoveryState.ResetLinkIssued));
        await store.CreateAsync(session);

        return store;
    }

    private sealed record ResetFixture(
        MockPasswordResetService Service,
        FakeTimeProvider Clock,
        Guid SessionId,
        Guid OperationId,
        string Token);

    private sealed class FakeTimeProvider(DateTimeOffset initialUtcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan amount) => _utcNow += amount;
    }

    private sealed class CountingPasswordResetService(
        IPasswordResetService inner) : IPasswordResetService
    {
        private int _completeCalls;
        private int _statusCalls;

        public int CompleteCalls => Volatile.Read(ref _completeCalls);
        public int StatusCalls => Volatile.Read(ref _statusCalls);

        public Task IssueResetLinkAsync(
            string accountId,
            Guid recoverySessionId,
            Guid operationId,
            CancellationToken cancellationToken = default)
        {
            return inner.IssueResetLinkAsync(
                accountId,
                recoverySessionId,
                operationId,
                cancellationToken);
        }

        public Task<ResetCompletionResult> CompleteResetAsync(
            string token,
            string newPassword,
            Guid operationId,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _completeCalls);
            return inner.CompleteResetAsync(
                token,
                newPassword,
                operationId,
                cancellationToken);
        }

        public Task<ResetCompletionResult> GetResetStatusAsync(
            string token,
            Guid operationId,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _statusCalls);
            return inner.GetResetStatusAsync(
                token,
                operationId,
                cancellationToken);
        }

        public Task<bool> IsResetCompletedForSessionAsync(
            Guid recoverySessionId,
            CancellationToken cancellationToken = default)
        {
            return inner.IsResetCompletedForSessionAsync(recoverySessionId, cancellationToken);
        }
    }

    private sealed class UnusedIdentityVerificationService : IIdentityVerificationService
    {
        public Task SendVerificationCodeAsync(
            string accountId,
            Guid recoverySessionId,
            CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public Task<VerificationResult> ValidateVerificationCodeAsync(
            string accountId,
            Guid recoverySessionId,
            string code,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(VerificationResult.NotFound);
        }
    }
}
