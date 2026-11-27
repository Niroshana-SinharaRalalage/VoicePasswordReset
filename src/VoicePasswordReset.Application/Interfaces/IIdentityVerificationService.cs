namespace VoicePasswordReset.Application.Interfaces;

public interface IIdentityVerificationService
{
    Task SendVerificationCodeAsync(
        string accountId,
        Guid recoverySessionId,
        CancellationToken cancellationToken = default);

    Task<VerificationResult> ValidateVerificationCodeAsync(
        string accountId,
        Guid recoverySessionId,
        string code,
        CancellationToken cancellationToken = default);
}

public enum VerificationResult
{
    Verified,
    InvalidCode,
    Exhausted,
    Expired,
    NotFound
}