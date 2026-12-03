namespace VoicePasswordReset.Infrastructure.VoiceLive;

public sealed class VoiceLiveOptions
{
    public const string SectionName = "VoiceLive";

    public string Endpoint { get; set; } =
        "https://voice-password-reset-resource.services.ai.azure.com/";

    public string Model { get; set; } = "gpt-realtime-2.1-datazone";

    public string Voice { get; set; } = "en-US-AvaNeural";

    public string Instructions { get; set; } =
        "You are a friendly and professional voice assistant. Respond naturally and conversationally. " +
        "Keep responses clear and concise. You are currently demonstrating a voice interaction system. " +
        "Do not claim to perform password resets or access user accounts.";
}
