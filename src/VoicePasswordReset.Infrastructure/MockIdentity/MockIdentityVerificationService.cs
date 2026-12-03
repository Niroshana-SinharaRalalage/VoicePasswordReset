using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using VoicePasswordReset.Application.Interfaces;
using VoicePasswordReset.Application.Models;

namespace VoicePasswordReset.Infrastructure.MockIdentity;

public class MockIdentityVerificationService :
    IIdentityVerificationService,
    IMockInboxService
{
    private readonly ILogger<MockIdentityVerificationService> _logger;
    private readonly IRecoverySessionStore _sessionStore;
    private readonly TimeProvider _timeProvider;

    private readonly ConcurrentDictionary<Guid, VerificationRecord> _records = new();

    public MockIdentityVerificationService(
        ILogger<MockIdentityVerificationService> logger,
        IRecoverySessionStore sessionStore,
        TimeProvider? timeProvider = null)
    {
        _logger = logger;
        _sessionStore = sessionStore;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<Guid?> GetLatestActiveSessionIdAsync(
        string accountId,
        CancellationToken cancellationToken = default)
    {
        var session = await _sessionStore.GetLatestActiveByAccountIdAsync(
            accountId, cancellationToken);
        return session?.Id;
    }

    public Task SendVerificationCodeAsync(
        string accountId,
        Guid recoverySessionId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var code = RandomNumberGenerator
            .GetInt32(0, 1_000_000)
            .ToString("D6");

        var now = _timeProvider.GetUtcNow();

        var record = new VerificationRecord
        {
            AccountId = accountId,
            CodeHash = HashCode(code),
            ExpiresAtUtc = now.Add(RecoverySession.VerificationWindow),
            SentAtUtc = now
        };

        if (!_records.TryAdd(recoverySessionId, record))
        {
            throw new InvalidOperationException(
                "A verification code has already been issued for this session.");
        }

        // Practice implementation:
        // The separate mock inbox reads this message.
        record.InboxMessage = new MockInboxMessage(
            accountId,
            code,
            now,
            record.ExpiresAtUtc);

        _logger.LogInformation(
            "Verification code delivered to mock inbox for session {SessionId}",
            recoverySessionId);

        return Task.CompletedTask;
    }

    public Task<VerificationResult> ValidateVerificationCodeAsync(
        string accountId,
        Guid recoverySessionId,
        string code,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Only a complete six-digit code is a verification attempt.
        // Partial speech fragments or malformed input must not consume attempts.
        if (code.Length != 6 ||
            !code.All(c => c >= '0' && c <= '9'))
        {
            return Task.FromResult(VerificationResult.InvalidCode);
        }

        if (!_records.TryGetValue(recoverySessionId, out var record))
        {
            return Task.FromResult(VerificationResult.NotFound);
        }

        lock (record)
        {
            if (record.AccountId != accountId)
            {
                return Task.FromResult(VerificationResult.NotFound);
            }

            // Expiry must be checked before returning an existing
            // verification success. A verified session without a reset
            // link must not remain usable after its deadline.
            if (_timeProvider.GetUtcNow() >= record.ExpiresAtUtc)
            {
                return Task.FromResult(VerificationResult.Expired);
            }

            if (record.Verified)
            {
                return Task.FromResult(VerificationResult.Verified);
            }

            if (record.Attempts >= 2)
            {
                return Task.FromResult(VerificationResult.Exhausted);
            }

            if (!string.Equals(
                record.CodeHash,
                HashCode(code),
                StringComparison.Ordinal))
            {
                record.Attempts++;

                return Task.FromResult(
                    record.Attempts >= 2
                        ? VerificationResult.Exhausted
                        : VerificationResult.InvalidCode);
            }

            record.Verified = true;

            return Task.FromResult(VerificationResult.Verified);
        }
    }

    public Task<MockInboxMessage?> GetMessageAsync(
        Guid recoverySessionId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_records.TryGetValue(recoverySessionId, out var record))
        {
            lock (record)
            {
                return Task.FromResult(record.InboxMessage);
            }
        }

        return Task.FromResult<MockInboxMessage?>(null);
    }

    private static string HashCode(string code)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(code));

        return Convert.ToHexString(hash);
    }

    private sealed class VerificationRecord
    {
        public string AccountId { get; init; } = string.Empty;
        public string CodeHash { get; init; } = string.Empty;
        public DateTimeOffset SentAtUtc { get; init; }
        public DateTimeOffset ExpiresAtUtc { get; init; }
        public int Attempts { get; set; }
        public bool Verified { get; set; }

        // Only the separate mock inbox can retrieve this.
        public MockInboxMessage? InboxMessage { get; set; }
    }
}
