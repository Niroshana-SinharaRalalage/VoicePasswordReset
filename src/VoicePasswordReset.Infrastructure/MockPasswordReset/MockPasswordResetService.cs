using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using VoicePasswordReset.Application.Interfaces;
using VoicePasswordReset.Application.Models;

namespace VoicePasswordReset.Infrastructure.MockPasswordReset;

public class MockPasswordResetService :
    IPasswordResetService,
    IMockResetLinkInbox
{
    private readonly ConcurrentDictionary<Guid, ResetLinkRecord> _links = new();
    private static readonly byte[] IdempotencyFingerprintKey = RandomNumberGenerator.GetBytes(32);
    private readonly string _baseUrl;
    private readonly TimeProvider _timeProvider;

    public MockPasswordResetService(
        IConfiguration configuration,
        TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _baseUrl = configuration["MockReset:BaseUrl"] ?? "https://localhost:7001/reset-password";
        //_baseUrl = configuration["MockReset:BaseUrl"] ?? "/reset-password";
    }

    public Task IssueResetLinkAsync(
        string accountId,
        Guid recoverySessionId,
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (operationId == Guid.Empty)
        {
            throw new ArgumentException(
                "Operation ID is required.",
                nameof(operationId));
        }

        var tokenBytes = RandomNumberGenerator.GetBytes(32);

        var token = Convert.ToBase64String(tokenBytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

        var now = _timeProvider.GetUtcNow();

        var candidate = new ResetLinkRecord
        {
            AccountId = accountId,
            RecoverySessionId = recoverySessionId,
            OperationId = operationId,
            TokenHash = HashToken(token),
            ResetUrl = $"{_baseUrl}#token={Uri.EscapeDataString(token)}",
            SentAtUtc = now,
            ExpiresAtUtc = now.AddMinutes(10)
        };

        // GetOrAdd publishes one record; unused candidates have no external side effects.
        var selected = _links.GetOrAdd(recoverySessionId, candidate);
        if (selected.OperationId != operationId)
        {
            throw new InvalidOperationException(
                "A different reset-link operation already exists for this recovery session.");
        }

        if (!string.Equals(selected.AccountId, accountId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "A different account is already bound to this recovery session.");
        }

        return Task.CompletedTask;
    }

    public Task<MockResetLinkMessage?> GetResetLinkAsync(
        Guid recoverySessionId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!_links.TryGetValue(recoverySessionId, out var record))
        {
            return Task.FromResult<MockResetLinkMessage?>(null);
        }

        var message = new MockResetLinkMessage(
            record.AccountId,
            record.ResetUrl,
            record.SentAtUtc,
            record.ExpiresAtUtc);

        return Task.FromResult<MockResetLinkMessage?>(message);
    }

    
    public Task<ResetCompletionResult> CompleteResetAsync(
        string token,
        string newPassword,
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(token) ||
            string.IsNullOrEmpty(newPassword) ||
            operationId == Guid.Empty)
        {
            return Task.FromResult(
                new ResetCompletionResult(
                    ResetCompletionStatus.InvalidOrExpired));
        }

        var suppliedHash = HashToken(token);

        var record = _links.Values.FirstOrDefault(
            item => CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(item.TokenHash),
                Encoding.UTF8.GetBytes(suppliedHash)));

        if (record is null)
        {
            return Task.FromResult(
                new ResetCompletionResult(
                    ResetCompletionStatus.InvalidOrExpired));
        }

        lock (record)
        {
            var fingerprint = CreatePasswordFingerprint(newPassword);

            // Has this exact operation already been processed?
            if (record.Operations.TryGetValue(
                operationId,
                out var existingOperation))
            {
                if (!string.Equals(
                    existingOperation.RequestFingerprint,
                    fingerprint,
                    StringComparison.Ordinal))
                {
                    return Task.FromResult(
                        new ResetCompletionResult(
                            ResetCompletionStatus.IdempotencyConflict));
                }

                // Same operation ID and same payload:
                // return the previously recorded result.
                return Task.FromResult(existingOperation.Result);
            }

            // Another operation already completed this token.
            if (record.Completed)
            {
                return Task.FromResult(
                    new ResetCompletionResult(
                        ResetCompletionStatus.TokenUsed));
            }

            if (_timeProvider.GetUtcNow() >= record.ExpiresAtUtc)
            {
                return Task.FromResult(
                    new ResetCompletionResult(
                        ResetCompletionStatus.InvalidOrExpired));
            }

            if (!IsPasswordValid(newPassword))
            {
                var policyResult = new ResetCompletionResult(
                    ResetCompletionStatus.PasswordPolicyFailed);

                record.Operations[operationId] = new ResetOperationRecord
                {
                    RequestFingerprint = fingerprint,
                    Result = policyResult
                };

                return Task.FromResult(policyResult);
            }

            // Simulate the enterprise password reset.
            // Never store the original password.
            var salt = RandomNumberGenerator.GetBytes(16);

            var passwordHash = Rfc2898DeriveBytes.Pbkdf2(
                newPassword,
                salt,
                210_000,
                HashAlgorithmName.SHA256,
                32);

            record.PasswordHash =
                $"{Convert.ToBase64String(salt)}.{Convert.ToBase64String(passwordHash)}";

            record.ReceiptId = Guid.NewGuid();
            record.CompletedAtUtc = DateTimeOffset.UtcNow;
            record.Completed = true;

            var result = new ResetCompletionResult(
                ResetCompletionStatus.Completed,
                record.ReceiptId,
                record.RecoverySessionId);

            // Record the result against this operation ID.
            record.Operations[operationId] = new ResetOperationRecord
            {
                RequestFingerprint = fingerprint,
                Result = result
            };

            return Task.FromResult(result);
        }
    }

    public Task<ResetCompletionResult> GetResetStatusAsync(
        string token,
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(token) ||
            operationId == Guid.Empty)
        {
            return Task.FromResult(
                new ResetCompletionResult(
                    ResetCompletionStatus.InvalidOrExpired));
        }

        var suppliedHash = HashToken(token);

        var record = _links.Values.FirstOrDefault(
            item => CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(item.TokenHash),
                Encoding.UTF8.GetBytes(suppliedHash)));

        if (record is null)
        {
            return Task.FromResult(
                new ResetCompletionResult(
                    ResetCompletionStatus.InvalidOrExpired));
        }

        lock (record)
        {
            if (!record.Operations.TryGetValue(
                operationId,
                out var existingOperation))
            {
                return Task.FromResult(
                    new ResetCompletionResult(
                        ResetCompletionStatus.OperationNotFound));
            }

            return Task.FromResult(existingOperation.Result);
        }
    }

    public Task<bool> IsResetCompletedForSessionAsync(
        Guid recoverySessionId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!_links.TryGetValue(recoverySessionId, out var record))
        {
            return Task.FromResult(false);
        }

        lock (record)
        {
            return Task.FromResult(record.Completed);
        }
    }

    private static string CreatePasswordFingerprint(string password)
    {
        var fingerprint = HMACSHA256.HashData(
            IdempotencyFingerprintKey,
            Encoding.UTF8.GetBytes(password));

        return Convert.ToHexString(fingerprint);
    }

    private static bool IsPasswordValid(string password)
    {
        return password.Length >= 12
            && password.Any(char.IsUpper)
            && password.Any(char.IsLower)
            && password.Any(char.IsDigit)
            && password.Any(c => !char.IsLetterOrDigit(c));
    }

    private static string HashToken(string token)
    {
        var hash = SHA256.HashData(
            Encoding.UTF8.GetBytes(token));

        return Convert.ToHexString(hash);
    }

    private sealed class ResetLinkRecord
    {
        public string AccountId { get; init; } = string.Empty;

        public Guid RecoverySessionId { get; init; }

        public string TokenHash { get; init; } = string.Empty;

        public string ResetUrl { get; init; } = string.Empty;

        public DateTimeOffset SentAtUtc { get; init; }

        public DateTimeOffset ExpiresAtUtc { get; init; }

        public bool Completed { get; set; }

        public Guid? ReceiptId { get; set; }

        public DateTimeOffset? CompletedAtUtc { get; set; }

        public string? PasswordHash { get; set; }

        public Guid OperationId { get; init; }

        public Dictionary<Guid, ResetOperationRecord> Operations { get; } = new();
    }

    private sealed class ResetOperationRecord
    {
        public string RequestFingerprint { get; init; } = string.Empty;

        public ResetCompletionResult Result { get; init; } =
            new(ResetCompletionStatus.InvalidOrExpired);
    }
}