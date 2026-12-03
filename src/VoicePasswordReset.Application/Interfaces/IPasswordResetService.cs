using VoicePasswordReset.Application.Models;

namespace VoicePasswordReset.Application.Interfaces;

public interface IPasswordResetService
{
    Task IssueResetLinkAsync(
        string accountId,
        Guid recoverySessionId,
        Guid operationId,
        CancellationToken cancellationToken = default);

    Task<ResetCompletionResult> CompleteResetAsync(
        string token,
        string newPassword,
        Guid operationId,
        CancellationToken cancellationToken = default);

    Task<ResetCompletionResult> GetResetStatusAsync(
        string token,
        Guid operationId,
        CancellationToken cancellationToken = default);

    Task<bool> IsResetCompletedForSessionAsync(
        Guid recoverySessionId,
        CancellationToken cancellationToken = default);
}
