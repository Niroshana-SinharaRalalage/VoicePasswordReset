namespace VoicePasswordReset.Application.Models;

public enum ResetCompletionStatus
{
    Pending,
    Completed,
    AlreadyCompleted,
    InvalidOrExpired,
    PasswordPolicyFailed,
    IdempotencyConflict,
    TokenUsed,
    OperationNotFound
}

public record ResetCompletionResult(
    ResetCompletionStatus Status,
    Guid? ReceiptId = null,
    Guid? RecoverySessionId = null);