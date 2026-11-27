namespace VoicePasswordReset.Application.Interfaces;

public interface IMockResetLinkInbox
{
    Task<MockResetLinkMessage?> GetResetLinkAsync(
        Guid recoverySessionId,
        CancellationToken cancellationToken = default);
}

public record MockResetLinkMessage(
    string AccountId,
    string ResetUrl,
    DateTimeOffset SentAtUtc,
    DateTimeOffset ExpiresAtUtc);
