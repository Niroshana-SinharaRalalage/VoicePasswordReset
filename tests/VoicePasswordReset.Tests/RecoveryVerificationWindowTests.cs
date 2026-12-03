using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.AspNetCore.Mvc;
using VoicePasswordReset.Api.Controllers;
using VoicePasswordReset.Application.Interfaces;
using VoicePasswordReset.Application.Models;
using VoicePasswordReset.Application.Services;
using VoicePasswordReset.Application.StateMachine;
using VoicePasswordReset.Infrastructure.MockIdentity;
using VoicePasswordReset.Infrastructure.MockPasswordReset;
using VoicePasswordReset.Infrastructure.MockTicketing;
using VoicePasswordReset.Infrastructure.Persistence;

namespace VoicePasswordReset.Tests;

public class RecoveryVerificationWindowTests
{
    [Fact]
    public async Task StartingRecovery_SetsSessionAndPasscodeWindowsToFourMinutes()
    {
        var store = new InMemoryRecoverySessionStore();
        var identity = new MockIdentityVerificationService(
            NullLogger<MockIdentityVerificationService>.Instance, store);
        var orchestrator = CreateOrchestrator(store, identity);

        var id = await orchestrator.StartRecoveryAsync("synthetic-account");
        var session = await store.GetAsync(id);
        var message = await identity.GetMessageAsync(id);

        Assert.NotNull(session);
        Assert.NotNull(message);
        Assert.Equal(TimeSpan.FromSeconds(240), session.ExpiresAtUtc - session.CreatedAtUtc);
        Assert.Equal(TimeSpan.FromSeconds(240), message.ExpiresAtUtc - message.SentAtUtc);
    }

    [Fact]
    public async Task Passcode_RemainsValidAfterTwoMinutesAndExpiresAtFourMinutes()
    {
        var clock = new TestClock();
        var store = new InMemoryRecoverySessionStore();
        var identity = new MockIdentityVerificationService(
            NullLogger<MockIdentityVerificationService>.Instance, store, clock);
        var id = Guid.NewGuid();
        await identity.SendVerificationCodeAsync("synthetic-account", id);
        var message = await identity.GetMessageAsync(id);
        Assert.NotNull(message);

        clock.Advance(TimeSpan.FromSeconds(239));
        Assert.Equal(VerificationResult.Verified,
            await identity.ValidateVerificationCodeAsync("synthetic-account", id, message.Code));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(VerificationResult.Expired,
            await identity.ValidateVerificationCodeAsync("synthetic-account", id, message.Code));
    }

    [Fact]
    public async Task ResetLinkRequest_RespectsExtendedSessionWindow()
    {
        var store = new InMemoryRecoverySessionStore();
        var identity = new MockIdentityVerificationService(
            NullLogger<MockIdentityVerificationService>.Instance, store);
        var orchestrator = CreateOrchestrator(store, identity);
        var now = DateTimeOffset.UtcNow;
        var active = VerifiedSession(now.AddSeconds(-180), now.AddSeconds(60));
        var expired = VerifiedSession(now.AddSeconds(-241), now.AddSeconds(-1));
        await store.CreateAsync(active);
        await store.CreateAsync(expired);

        Assert.True(await orchestrator.RequestResetLinkAsync(active.Id, Guid.NewGuid()));
        Assert.False(await orchestrator.RequestResetLinkAsync(expired.Id, Guid.NewGuid()));
    }

    [Fact]
    public async Task RecoveryController_LogsIdentifiersAndOutcomesWithoutVerificationCodes()
    {
        var store = new InMemoryRecoverySessionStore();
        var identity = new MockIdentityVerificationService(
            NullLogger<MockIdentityVerificationService>.Instance, store);
        var logger = new RecordingLogger<RecoveryController>();
        var controller = new RecoveryController(CreateOrchestrator(store, identity), logger);
        const string accountId = "synthetic-account";

        Assert.IsType<AcceptedResult>(await controller.StartRecovery(new StartRecoveryRequest(accountId), default));
        var session = await store.GetLatestActiveByAccountIdAsync(accountId);
        Assert.NotNull(session);
        var message = await identity.GetMessageAsync(session.Id);
        Assert.NotNull(message);
        var wrongCode = message.Code == "123456" ? "654321" : "123456";

        Assert.IsType<BadRequestObjectResult>(
            await controller.VerifyCode(new RecoveryController.VerifyCodeRequest(session.Id, wrongCode), default));
        Assert.IsType<OkObjectResult>(
            await controller.VerifyCode(new RecoveryController.VerifyCodeRequest(session.Id, message.Code), default));
        var operationId = Guid.NewGuid();
        Assert.IsType<AcceptedResult>(
            await controller.RequestResetLink(session.Id, new RequestResetLinkRequest(operationId), default));

        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Information &&
            entry.Message.Contains(accountId) && entry.Message.Contains(session.Id.ToString()));
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning &&
            entry.Message.Contains(session.Id.ToString()) && entry.Message.Contains("InvalidCode"));
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Information &&
            entry.Message.Contains(session.Id.ToString()) && entry.Message.Contains(operationId.ToString()));
        Assert.All(logger.Entries, entry =>
        {
            Assert.DoesNotMatch($@"(?<![0-9a-f]){message.Code}(?![0-9a-f])", entry.Message);
            Assert.DoesNotMatch($@"(?<![0-9a-f]){wrongCode}(?![0-9a-f])", entry.Message);
        });
    }

    [Fact]
    public async Task RecoveryController_DoesNotLogInvalidReasonOrCode()
    {
        var store = new InMemoryRecoverySessionStore();
        var identity = new MockIdentityVerificationService(
            NullLogger<MockIdentityVerificationService>.Instance, store);
        var logger = new RecordingLogger<RecoveryController>();
        var controller = new RecoveryController(CreateOrchestrator(store, identity), logger);
        var sessionId = Guid.NewGuid();
        const string sensitiveInput = "invalid-sensitive-input";

        Assert.IsType<BadRequestObjectResult>(
            await controller.VerifyCode(new RecoveryController.VerifyCodeRequest(sessionId, sensitiveInput), default));
        Assert.IsType<BadRequestObjectResult>(
            await controller.Escalate(sessionId, new RecoveryController.EscalationRequestDto(sensitiveInput), default));

        Assert.Equal(2, logger.Entries.Count(entry => entry.Level == LogLevel.Warning));
        Assert.All(logger.Entries, entry => Assert.DoesNotContain(sensitiveInput, entry.Message));
    }

    private static RecoveryOrchestrator CreateOrchestrator(
        IRecoverySessionStore store, IIdentityVerificationService identity) =>
        new(store, identity,
            new MockPasswordResetService(new ConfigurationBuilder().Build()),
            new MockTicketService());

    private static RecoverySession VerifiedSession(DateTimeOffset created, DateTimeOffset expires)
    {
        var session = new RecoverySession
        {
            Id = Guid.NewGuid(),
            AccountId = "synthetic-account",
            CreatedAtUtc = created,
            ExpiresAtUtc = expires
        };
        Assert.True(session.TryTransitionTo(RecoveryState.VerificationSucceeded));
        return session;
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan duration) => _now += duration;
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
