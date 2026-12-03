using Azure;

namespace VoicePasswordReset.Infrastructure.AcsCallAutomation;

public interface IAcsCallAutomationOperations
{
    Task AnswerIncomingCallAsync(
        string incomingCallContext,
        Uri callbackUri,
        CancellationToken cancellationToken);

    Task PlayGreetingAsync(
        string callConnectionId,
        CancellationToken cancellationToken);

    Task HangUpAsync(
        string callConnectionId,
        CancellationToken cancellationToken);

    IReadOnlyList<AcsCallAutomationEvent> ParseEvents(BinaryData payload);
}

public enum AcsCallAutomationEventKind
{
    CallConnected,
    CallDisconnected,
    AnswerFailed,
    PlayCompleted,
    PlayFailed
}

public sealed record AcsCallAutomationEvent(
    AcsCallAutomationEventKind Kind,
    string? CallConnectionId);
