namespace VoicePasswordReset.Application.StateMachine;

public static class RecoveryStateTransitions
{
    private static readonly IReadOnlyDictionary<RecoveryState, RecoveryState[]>
        AllowedTransitions =
            new Dictionary<RecoveryState, RecoveryState[]>
            {
                [RecoveryState.VerificationPending] =
                [
                    RecoveryState.VerificationSucceeded,
                    RecoveryState.VerificationExhausted,
                    RecoveryState.Expired,
                    RecoveryState.Cancelled,
                    RecoveryState.Escalated
                ],

                [RecoveryState.VerificationExhausted] =
                [
                    RecoveryState.Escalated
                ],

                [RecoveryState.VerificationSucceeded] =
                [
                    RecoveryState.ResetLinkIssued,
                    RecoveryState.Expired,
                    RecoveryState.Cancelled,
                    RecoveryState.Escalated
                ],

                [RecoveryState.ResetLinkIssued] =
                [
                    RecoveryState.PasswordResetPending,
                    RecoveryState.Expired,
                    RecoveryState.Cancelled,
                    RecoveryState.Escalated
                ],

                [RecoveryState.PasswordResetPending] =
                [
                    RecoveryState.PasswordResetCompleted,
                    RecoveryState.PasswordResetFailed,
                    RecoveryState.Escalated
                ],

                [RecoveryState.PasswordResetCompleted] =
                [
                    RecoveryState.TicketCompleted
                ],

                [RecoveryState.Escalated] =
                [
                    RecoveryState.PasswordResetCompleted,
                    RecoveryState.TicketCompleted
                ]
            };

    public static bool CanTransition(
        RecoveryState current,
        RecoveryState next)
    {
        return AllowedTransitions.TryGetValue(current, out var allowed)
            && allowed.Contains(next);
    }
}
