using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace VoicePasswordReset.Infrastructure.AcsCallAutomation;

public sealed class AcsCallAutomationService(
    IAcsCallAutomationOperations operations,
    InMemoryAcsEventDeduplicator deduplicator,
    IOptions<AcsCallAutomationOptions> options,
    ILogger<AcsCallAutomationService> logger) : IAcsCallAutomationService
{
    private readonly AcsCallAutomationOptions _options = options.Value;

    public async Task<bool> TryAnswerIncomingCallAsync(
        string eventId,
        string incomingCallContext,
        CancellationToken cancellationToken)
    {
        EnsureEnabled();

        return await deduplicator.ExecuteAsync(
            $"incoming:{eventId}",
            token => operations.AnswerIncomingCallAsync(
                incomingCallContext,
                _options.CreateCallEventsCallbackUri(),
                token),
            cancellationToken);
    }

    public async Task ProcessCallEventsAsync(
        BinaryData payload,
        CancellationToken cancellationToken)
    {
        EnsureEnabled();

        foreach (var callEvent in operations.ParseEvents(payload))
        {
            if (callEvent.Kind == AcsCallAutomationEventKind.CallDisconnected)
            {
                logger.LogInformation("ACS call disconnected.");
                continue;
            }

            if (callEvent.Kind == AcsCallAutomationEventKind.AnswerFailed)
            {
                logger.LogWarning("ACS failed to answer an incoming call.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(callEvent.CallConnectionId))
            {
                logger.LogWarning("ACS call operation event is missing its connection ID.");
                continue;
            }

            var callId = callEvent.CallConnectionId;
            switch (callEvent.Kind)
            {
                case AcsCallAutomationEventKind.CallConnected:
                    try
                    {
                        await deduplicator.ExecuteAsync(
                            $"connected:{callId}",
                            token => operations.PlayGreetingAsync(callId, token),
                            cancellationToken,
                            blockedByKey: $"hangup:{callId}");
                    }
                    catch (AcsOperationFailedException exception)
                    {
                        logger.LogWarning(
                            "ACS greeting request failed with state {State}, status {Status} and error type {ErrorType}; ending the call.",
                            exception.State, exception.ServiceStatus, exception.ErrorType);
                        await HangUpAsync(callId, cancellationToken);
                        throw;
                    }

                    break;

                case AcsCallAutomationEventKind.PlayCompleted:
                case AcsCallAutomationEventKind.PlayFailed:
                    await HangUpAsync(callId, cancellationToken);
                    break;
            }
        }
    }

    private Task<bool> HangUpAsync(string callId, CancellationToken cancellationToken) =>
        deduplicator.ExecuteAsync(
            $"hangup:{callId}",
            token => operations.HangUpAsync(callId, token),
            cancellationToken);

    private void EnsureEnabled()
    {
        if (!_options.Enabled)
        {
            throw new InvalidOperationException("ACS Call Automation is not enabled.");
        }
    }
}
