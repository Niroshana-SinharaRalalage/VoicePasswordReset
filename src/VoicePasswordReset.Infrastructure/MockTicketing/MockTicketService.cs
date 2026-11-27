using System.Collections.Concurrent;
using VoicePasswordReset.Application.Interfaces;

namespace VoicePasswordReset.Infrastructure.MockTicketing;

public class MockTicketService : ITicketService
{
    private readonly ConcurrentDictionary<Guid, TicketRecord> _tickets = new();

    public Task<TicketResult> CreateOrUpdateAsync(
        Guid recoverySessionId,
        string accountId,
        string outcome,
        Guid? resetReceiptId,
        string? reason,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var ticket = _tickets.GetOrAdd(
            recoverySessionId,
            _ => new TicketRecord
            {
                TicketId = Guid.NewGuid(),
                RecoverySessionId = recoverySessionId,
                AccountId = accountId
            });

        lock (ticket)
        {
            ticket.Outcome = outcome;
            ticket.ResetReceiptId = resetReceiptId;
            ticket.Reason = reason;
            ticket.UpdatedAtUtc = DateTimeOffset.UtcNow;
            ticket.Status = outcome == "Escalated"
                ? "Open"
                : "Completed";

            return Task.FromResult(
                new TicketResult(ticket.TicketId, ticket.Status));
        }
    }

    private sealed class TicketRecord
    {
        public Guid TicketId { get; init; }
        public Guid RecoverySessionId { get; init; }
        public string AccountId { get; init; } = string.Empty;
        public string Outcome { get; set; } = string.Empty;
        public Guid? ResetReceiptId { get; set; }
        public string? Reason { get; set; }
        public string Status { get; set; } = string.Empty;
        public DateTimeOffset UpdatedAtUtc { get; set; }
    }
}
