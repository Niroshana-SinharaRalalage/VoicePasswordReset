using Azure.AI.VoiceLive;

namespace VoicePasswordReset.Infrastructure.VoiceLive;

public static class VoiceLiveSessionConfiguration
{
    public const int AudioSampleRate = 24000;

    public static VoiceLiveSessionOptions Create(VoiceLiveOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var session = new VoiceLiveSessionOptions
        {
            Model = options.Model,
            Instructions = options.Instructions,
            Voice = new AzureStandardVoice(options.Voice),
            InputAudioFormat = InputAudioFormat.Pcm16,
            OutputAudioFormat = OutputAudioFormat.Pcm16,
            InputAudioSamplingRate = AudioSampleRate,
            InputAudioTranscription = new AudioInputTranscriptionOptions(
                AudioInputTranscriptionOptionsModel.AzureSpeech)
            {
                Language = "en-US"
            },
            TurnDetection = new AzureSemanticVadTurnDetection
            {
                PrefixPadding = TimeSpan.FromMilliseconds(300),
                SilenceDuration = TimeSpan.FromMilliseconds(500),
                CreateResponse = true,
                InterruptResponse = true
            }
        };

        session.Modalities.Clear();
        session.Modalities.Add(InteractionModality.Text);
        session.Modalities.Add(InteractionModality.Audio);
        return session;
    }
}
