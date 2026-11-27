namespace VoicePasswordReset.Application.Models;

public record EscalationRequest(
    Guid SessionId,
    string Reason);
