using System.Net;
using Azure.AI.VoiceLive;
using VoicePasswordReset.Api.Voice;
using VoicePasswordReset.Infrastructure.VoiceLive;

namespace VoicePasswordReset.Tests;

public class VoiceLiveSessionConfigurationTests
{
    [Fact]
    public void Create_UsesConfiguredRealtimeModelAndAudioSessionSettings()
    {
        var options = new VoiceLiveOptions();

        var session = VoiceLiveSessionConfiguration.Create(options);

        Assert.Equal("gpt-realtime-2.1-datazone", session.Model);
        Assert.Equal(options.Instructions, session.Instructions);
        Assert.IsType<AzureStandardVoice>(session.Voice);
        Assert.Equal(InputAudioFormat.Pcm16, session.InputAudioFormat);
        Assert.Equal(OutputAudioFormat.Pcm16, session.OutputAudioFormat);
        Assert.Equal(24000, session.InputAudioSamplingRate);
        Assert.IsType<AzureSemanticVadTurnDetection>(session.TurnDetection);
        Assert.Contains(InteractionModality.Text, session.Modalities);
        Assert.Contains(InteractionModality.Audio, session.Modalities);
        Assert.Empty(session.Tools);
    }

    [Theory]
    [InlineData(true, "localhost:5262", "http", "http://localhost:5262", true)]
    [InlineData(true, "127.0.0.1:5262", "http", "http://127.0.0.1:5262", true)]
    [InlineData(true, "voice-password-reset-api.azurecontainerapps.io", "https", null, false)]
    [InlineData(false, "localhost:5262", "http", "http://localhost:5262", false)]
    public void WebSocketAccessPolicy_RestrictsAnonymousAccessToDevelopmentLoopback(
        bool isDevelopment,
        string host,
        string scheme,
        string? origin,
        bool expected)
    {
        Assert.Equal(
            expected,
            VoiceWebSocketAccessPolicy.IsAllowed(
                isDevelopment,
                host,
                scheme,
                IPAddress.Loopback,
                origin));
    }

    [Fact]
    public void WebSocketAccessPolicy_RejectsRemotePeersAndMissingPeerAddress()
    {
        Assert.False(
            VoiceWebSocketAccessPolicy.IsAllowed(
                true,
                "localhost:5262",
                "http",
                IPAddress.Parse("192.0.2.10"),
                "http://localhost:5262"));
        Assert.False(
            VoiceWebSocketAccessPolicy.IsAllowed(
                true,
                "localhost:5262",
                "http",
                remoteAddress: null,
                "http://localhost:5262"));
        Assert.False(
            VoiceWebSocketAccessPolicy.IsAllowed(
                isDevelopment: true,
                hostWithPort: null,
                scheme: "http",
                remoteAddress: IPAddress.Loopback,
                origin: "http://localhost:5262"));
        Assert.False(
            VoiceWebSocketAccessPolicy.IsAllowed(
                true,
                "localhost:5262",
                "http",
                IPAddress.Loopback,
                "http://attacker.example"));
    }
}
