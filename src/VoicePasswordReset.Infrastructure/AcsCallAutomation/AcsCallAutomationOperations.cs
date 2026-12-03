using Azure;
using Azure.Communication.CallAutomation;
using Microsoft.Extensions.Options;

namespace VoicePasswordReset.Infrastructure.AcsCallAutomation;

public sealed class AcsCallAutomationOperations(
    AcsCallAutomationClientFactory clientFactory,
    IOptions<AcsCallAutomationOptions> options) : IAcsCallAutomationOperations
{
    private const string Greeting =
        "Hello, thanks for calling. This service is currently being set up. Goodbye.";

    public async Task AnswerIncomingCallAsync(
        string incomingCallContext,
        Uri callbackUri,
        CancellationToken cancellationToken)
    {
        var answerOptions = new AnswerCallOptions(
            incomingCallContext,
            callbackUri)
        {
            CallIntelligenceOptions = new CallIntelligenceOptions
            {
                CognitiveServicesEndpoint = new Uri(
                    options.Value.CognitiveServicesEndpoint,
                    UriKind.Absolute)
            }
        };
        await clientFactory.CreateClient().AnswerCallAsync(answerOptions, cancellationToken);
    }

    public async Task PlayGreetingAsync(
        string callConnectionId,
        CancellationToken cancellationToken)
    {
        var callMedia = clientFactory.CreateClient()
            .GetCallConnection(callConnectionId)
            .GetCallMedia();

        await callMedia.PlayToAllAsync(
            new TextSource(Greeting)
            {
                VoiceName = "en-US-AvaNeural"
            },
            cancellationToken);
    }

    public async Task HangUpAsync(
        string callConnectionId,
        CancellationToken cancellationToken)
    {
        await clientFactory.CreateClient()
            .GetCallConnection(callConnectionId)
            .HangUpAsync(forEveryone: true, cancellationToken);
    }

    public IReadOnlyList<AcsCallAutomationEvent> ParseEvents(BinaryData payload)
    {
        return CallAutomationEventParser.ParseMany(payload)
            .Select(callEvent => callEvent switch
            {
                CallConnected connected => new AcsCallAutomationEvent(
                    AcsCallAutomationEventKind.CallConnected,
                    connected.CallConnectionId),
                CallDisconnected disconnected => new AcsCallAutomationEvent(
                    AcsCallAutomationEventKind.CallDisconnected,
                    disconnected.CallConnectionId),
                AnswerFailed failed => new AcsCallAutomationEvent(
                    AcsCallAutomationEventKind.AnswerFailed,
                    failed.CallConnectionId),
                PlayCompleted completed => new AcsCallAutomationEvent(
                    AcsCallAutomationEventKind.PlayCompleted,
                    completed.CallConnectionId),
                PlayFailed failed => new AcsCallAutomationEvent(
                    AcsCallAutomationEventKind.PlayFailed,
                    failed.CallConnectionId),
                _ => null
            })
            .Where(callEvent => callEvent is not null)
            .Select(callEvent => callEvent!)
            .ToArray();
    }
}
