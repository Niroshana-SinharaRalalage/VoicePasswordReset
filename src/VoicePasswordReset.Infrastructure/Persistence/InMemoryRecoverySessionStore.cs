using System.Collections.Concurrent;
using VoicePasswordReset.Application.Interfaces;
using VoicePasswordReset.Application.Models;
using VoicePasswordReset.Application.StateMachine;

namespace VoicePasswordReset.Infrastructure.Persistence;

public class InMemoryRecoverySessionStore : IRecoverySessionStore
{
    private readonly ConcurrentDictionary<Guid, RecoverySession> _sessions = new();

    public Task CreateAsync(
        RecoverySession session,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!_sessions.TryAdd(session.Id, session))
        {
            throw new InvalidOperationException(
                "Recovery session already exists.");
        }

        return Task.CompletedTask;
    }

    public Task<RecoverySession?> GetAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _sessions.TryGetValue(sessionId, out var session);

        return Task.FromResult(session);
    }

    public Task<RecoverySession?> GetLatestActiveByAccountIdAsync(
        string accountId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;
        var session = _sessions.Values
            .Where(session =>
                string.Equals(session.AccountId, accountId, StringComparison.Ordinal) &&
                session.ExpiresAtUtc > now &&
                session.State is not (RecoveryState.Expired or RecoveryState.Cancelled or
                    RecoveryState.PasswordResetCompleted or RecoveryState.PasswordResetFailed or
                    RecoveryState.TicketCompleted))
            .OrderByDescending(session => session.CreatedAtUtc)
            .ThenByDescending(session => session.Id)
            .FirstOrDefault();

        return Task.FromResult(session);
    }

    public Task UpdateAsync(
        RecoverySession session,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!_sessions.ContainsKey(session.Id))
        {
            throw new KeyNotFoundException("Recovery session not found.");
        }

        _sessions[session.Id] = session;

        return Task.CompletedTask;
    }
}