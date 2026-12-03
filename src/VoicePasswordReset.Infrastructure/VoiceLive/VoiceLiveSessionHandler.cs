using System.Buffers;
using System.Net.WebSockets;
using System.Text.Json;
using Azure.AI.VoiceLive;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace VoicePasswordReset.Infrastructure.VoiceLive;

public sealed class VoiceLiveSessionHandler
{
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    private readonly VoiceLiveClient _client;
    private readonly VoiceLiveOptions _options;
    private readonly ILogger<VoiceLiveSessionHandler> _logger;

    public VoiceLiveSessionHandler(
        VoiceLiveClientFactory clientFactory,
        IOptions<VoiceLiveOptions> options,
        ILogger<VoiceLiveSessionHandler> logger)
    {
        _client = clientFactory.CreateClient();
        _options = options.Value;
        _logger = logger;
    }

    public async Task HandleAsync(
        WebSocket browserSocket,
        CancellationToken cancellationToken)
    {
        using var sessionCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        try
        {
            await using var voiceSession = await _client.StartSessionAsync(
                VoiceLiveSessionConfiguration.Create(_options),
                sessionCancellation.Token);

            await SendJsonAsync(
                browserSocket,
                new VoiceMessage("status", State: "connected"),
                sessionCancellation.Token);

            var browserToVoice = ForwardBrowserAudioAsync(
                browserSocket,
                voiceSession,
                sessionCancellation.Token);
            var voiceToBrowser = ForwardVoiceEventsAsync(
                browserSocket,
                voiceSession,
                sessionCancellation.Token);

            await Task.WhenAny(browserToVoice, voiceToBrowser);
            sessionCancellation.Cancel();

            try
            {
                await Task.WhenAll(browserToVoice, voiceToBrowser);
            }
            catch (OperationCanceledException) when (sessionCancellation.IsCancellationRequested)
            {
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            _logger.LogWarning(
                "Voice Live session ended with {ExceptionType}.",
                exception.GetType().Name);

            if (browserSocket.State == WebSocketState.Open)
            {
                try
                {
                    await SendJsonAsync(
                        browserSocket,
                        new VoiceMessage(
                            "error",
                            Message: "The voice service is temporarily unavailable. Please try again."),
                        cancellationToken);
                }
                catch (Exception sendException) when (
                    sendException is WebSocketException or OperationCanceledException)
                {
                }
            }
        }
        finally
        {
            sessionCancellation.Cancel();
            if (browserSocket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                try
                {
                    await browserSocket.CloseAsync(
                        WebSocketCloseStatus.NormalClosure,
                        "Conversation ended",
                        CancellationToken.None);
                }
                catch (WebSocketException)
                {
                }
            }
        }
    }

    private static async Task ForwardBrowserAudioAsync(
        WebSocket browserSocket,
        VoiceLiveSession voiceSession,
        CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(8192);
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var result = await browserSocket.ReceiveAsync(
                    buffer.AsMemory(),
                    cancellationToken);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return;
                }

                if (result.MessageType != WebSocketMessageType.Binary)
                {
                    throw new WebSocketException(
                        WebSocketError.InvalidMessageType,
                        "Only binary PCM16 audio frames are accepted.");
                }

                if (result.Count > 0)
                {
                    await voiceSession.SendInputAudioAsync(
                        buffer.AsMemory(0, result.Count).ToArray(),
                        cancellationToken);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    private static async Task ForwardVoiceEventsAsync(
        WebSocket browserSocket,
        VoiceLiveSession voiceSession,
        CancellationToken cancellationToken)
    {
        await foreach (var update in voiceSession.GetUpdatesAsync(cancellationToken))
        {
            switch (update)
            {
                case SessionUpdateConversationItemInputAudioTranscriptionCompleted transcript:
                    await SendJsonAsync(
                        browserSocket,
                        new VoiceMessage(
                            "transcript",
                            Role: "user",
                            Text: transcript.Transcript,
                            IsFinal: true),
                        cancellationToken);
                    break;

                case SessionUpdateResponseAudioTranscriptDelta transcriptDelta:
                    await SendJsonAsync(
                        browserSocket,
                        new VoiceMessage(
                            "transcript",
                            Role: "assistant",
                            Text: transcriptDelta.Delta,
                            IsFinal: false),
                        cancellationToken);
                    break;

                case SessionUpdateResponseAudioDelta audioDelta:
                    await browserSocket.SendAsync(
                        audioDelta.Delta.ToMemory(),
                        WebSocketMessageType.Binary,
                        endOfMessage: true,
                        cancellationToken);
                    await SendJsonAsync(
                        browserSocket,
                        new VoiceMessage(
                            "status",
                            State: "speaking",
                            SampleRate: VoiceLiveSessionConfiguration.AudioSampleRate),
                        cancellationToken);
                    break;

                case SessionUpdateInputAudioBufferSpeechStarted:
                    await SendJsonAsync(
                        browserSocket,
                        new VoiceMessage("status", State: "listening"),
                        cancellationToken);
                    break;

                case SessionUpdateInputAudioBufferSpeechStopped:
                    await SendJsonAsync(
                        browserSocket,
                        new VoiceMessage("status", State: "thinking"),
                        cancellationToken);
                    break;

                case SessionUpdateResponseDone:
                    await SendJsonAsync(
                        browserSocket,
                        new VoiceMessage("status", State: "listening"),
                        cancellationToken);
                    break;

                case SessionUpdateError:
                    await SendJsonAsync(
                        browserSocket,
                        new VoiceMessage(
                            "error",
                            Message: "The voice service could not process that turn."),
                        cancellationToken);
                    break;
            }
        }
    }

    private static async Task SendJsonAsync(
        WebSocket socket,
        VoiceMessage message,
        CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);
        await socket.SendAsync(
            payload.AsMemory(),
            WebSocketMessageType.Text,
            endOfMessage: true,
            cancellationToken);
    }

    private sealed record VoiceMessage(
        string Type,
        string? State = null,
        string? Role = null,
        string? Text = null,
        bool? IsFinal = null,
        string? Message = null,
        int? SampleRate = null);
}
