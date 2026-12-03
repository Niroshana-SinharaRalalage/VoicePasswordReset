namespace VoicePasswordReset.Api.OpenApi;

public sealed record MessageResponse(string Message);

/// <summary>Identifies the latest active recovery session for an account.</summary>
public sealed record MockInboxSessionResponse(Guid SessionId);

public sealed record RecoveryStartedResponse(
    string Message,
    Guid SessionId);

/// <summary>Reports whether the password reset for a recovery session is confirmed.</summary>
public sealed record RecoveryStatusResponse(Guid SessionId, string Code);

public sealed record EscalationAcceptedResponse(
    string Message,
    Guid TicketId,
    string Status);

public sealed record PasswordResetCompletedResponse(
    string Code,
    string Message,
    Guid ReceiptId);

public sealed record PasswordResetErrorResponse(
    string Code,
    string Message);

public sealed record ResetConfirmedResponse(
    string Code,
    string Message,
    Guid OperationId,
    Guid ReceiptId);

public sealed record ResetPendingResponse(
    string Code,
    string Message,
    Guid OperationId);

public sealed record ResetPolicyFailedResponse(
    string Code,
    string Message,
    Guid OperationId);

public sealed record ResetOperationNotFoundResponse(
    string Code,
    string Message,
    Guid OperationId);

public sealed record ResetStatusUnavailableResponse(
    string Code,
    string Message);

public sealed record ResetIdempotencyConflictResponse(
    string Code,
    string Message,
    Guid OperationId);

public sealed record ResetTokenUsedResponse(
    string Code,
    string Message);
