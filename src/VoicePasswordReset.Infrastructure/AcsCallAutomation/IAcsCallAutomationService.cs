namespace VoicePasswordReset.Infrastructure.AcsCallAutomation;

public interface IAcsCallAutomationService
{
    Task<bool> TryAnswerIncomingCallAsync(
        string eventId,
        string incomingCallContext,
        CancellationToken cancellationToken);

    Task ProcessCallEventsAsync(
        BinaryData payload,
        CancellationToken cancellationToken);
}
