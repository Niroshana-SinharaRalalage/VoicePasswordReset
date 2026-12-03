using VoicePasswordReset.Application.Models;

namespace VoicePasswordReset.Application.Interfaces;

public interface IRecoverySessionStore
{
    Task CreateAsync(
        RecoverySession session,
        CancellationToken cancellationToken = default);

    Task<RecoverySession?> GetAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default);

    Task<RecoverySession?> GetLatestActiveByAccountIdAsync(
        string accountId,
        CancellationToken cancellationToken = default);

    Task UpdateAsync(
        RecoverySession session,
        CancellationToken cancellationToken = default);
}