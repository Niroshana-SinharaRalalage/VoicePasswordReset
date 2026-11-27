using System.Collections.Concurrent;
using VoicePasswordReset.Application.Interfaces;
using VoicePasswordReset.Application.Models;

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