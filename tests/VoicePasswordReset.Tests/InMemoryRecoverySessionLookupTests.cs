using VoicePasswordReset.Application.Models;
using VoicePasswordReset.Application.StateMachine;
using VoicePasswordReset.Infrastructure.Persistence;

namespace VoicePasswordReset.Tests;

public class InMemoryRecoverySessionLookupTests
{
    [Fact]
    public async Task Lookup_SelectsLatestNonTerminalUnexpiredSessionForExactAccount()
    {
        var store = new InMemoryRecoverySessionStore();
        var now = DateTimeOffset.UtcNow;
        var latest = Session("account", now.AddSeconds(-10), now.AddSeconds(30));
        var expired = Session("account", now.AddSeconds(-5), now.AddSeconds(-1));
        var completed = Session("account", now.AddSeconds(-1), now.AddSeconds(30));
        Assert.True(completed.TryTransitionTo(RecoveryState.VerificationSucceeded));
        Assert.True(completed.TryTransitionTo(RecoveryState.ResetLinkIssued));
        Assert.True(completed.TryTransitionTo(RecoveryState.PasswordResetPending));
        Assert.True(completed.TryTransitionTo(RecoveryState.PasswordResetCompleted));

        foreach (var session in new[]
        {
            Session("account", now.AddSeconds(-20), now.AddSeconds(30)),
            latest,
            expired,
            completed,
            Session("Account", now, now.AddSeconds(30))
        })
        {
            await store.CreateAsync(session);
        }

        Assert.Equal(latest.Id, (await store.GetLatestActiveByAccountIdAsync("account"))?.Id);
        Assert.Null(await store.GetLatestActiveByAccountIdAsync("unknown"));
    }

    [Fact]
    public async Task Lookup_ReturnsNullWhenOnlyExpiredOrCancelledSessionsExist()
    {
        var store = new InMemoryRecoverySessionStore();
        var now = DateTimeOffset.UtcNow;
        var cancelled = Session("account", now, now.AddSeconds(30));
        Assert.True(cancelled.TryTransitionTo(RecoveryState.Cancelled));
        await store.CreateAsync(cancelled);
        await store.CreateAsync(Session("account", now.AddMinutes(-3), now.AddSeconds(-1)));

        Assert.Null(await store.GetLatestActiveByAccountIdAsync("account"));
    }

    private static RecoverySession Session(string account, DateTimeOffset created, DateTimeOffset expires) =>
        new() { Id = Guid.NewGuid(), AccountId = account, CreatedAtUtc = created, ExpiresAtUtc = expires };
}
