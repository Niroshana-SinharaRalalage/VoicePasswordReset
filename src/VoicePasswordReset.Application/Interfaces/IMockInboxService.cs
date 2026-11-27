namespace VoicePasswordReset.Application.Interfaces;

public interface IMockInboxService
{
    Task<MockInboxMessage?> GetMessageAsync(
        Guid recoverySessionId,
        CancellationToken cancellationToken = default);
}

public record MockInboxMessage(
    string AccountId,
    string Code,
    DateTimeOffset SentAtUtc,
    DateTimeOffset ExpiresAtUtc);
