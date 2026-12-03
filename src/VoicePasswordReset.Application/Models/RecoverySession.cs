using VoicePasswordReset.Application.StateMachine;

namespace VoicePasswordReset.Application.Models;

public class RecoverySession
{
    public static readonly TimeSpan VerificationWindow = TimeSpan.FromSeconds(240);

    public Guid Id { get; init; }

    public string AccountId { get; init; } = string.Empty;

    public RecoveryState State { get; private set; } =  RecoveryState.VerificationPending;

    public DateTimeOffset CreatedAtUtc { get; init; }

    public DateTimeOffset ExpiresAtUtc { get; init; }

    public Guid? ResetLinkOperationId { get; set; }

    public bool IsExpired =>
        DateTimeOffset.UtcNow >= ExpiresAtUtc;

    public bool TryTransitionTo(RecoveryState nextState)
    {
        if (!RecoveryStateTransitions.CanTransition(State, nextState))
        {
            return false;
        }

        State = nextState;

        return true;
    }
}