namespace VoicePasswordReset.Application.StateMachine;

public enum RecoveryState
{
    // Initial recovery flow
    VerificationPending,

    // Verification outcomes
    VerificationSucceeded,
    VerificationExhausted,

    // Reset flow
    ResetLinkIssued,
    PasswordResetPending,
    PasswordResetCompleted,
    PasswordResetFailed,

    // Other terminal or operational outcomes
    Expired,
    Cancelled,
    Escalated,
    TicketCompleted
}