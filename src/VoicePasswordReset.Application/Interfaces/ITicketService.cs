namespace VoicePasswordReset.Application.Interfaces;

public interface ITicketService
{
    Task<TicketResult> CreateOrUpdateAsync(
        Guid recoverySessionId,
        string accountId,
        string outcome,
        Guid? resetReceiptId,
        string? reason,
        CancellationToken cancellationToken = default);
}

public record TicketResult(
    Guid TicketId,
    string Status);
