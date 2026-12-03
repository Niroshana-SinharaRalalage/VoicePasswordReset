namespace VoicePasswordReset.Application.Interfaces;

public interface IMockInboxService
{
    Task<Guid?> GetLatestActiveSessionIdAsync(
        string accountId,
        CancellationToken cancellationToken = default);

    Task<MockInboxMessage?> GetMessageAsync(
        Guid recoverySessionId,
        CancellationToken cancellationToken = default);
}

public record MockInboxMessage(
    string AccountId,
    string Code,
    DateTimeOffset SentAtUtc,
    DateTimeOffset ExpiresAtUtc);
