using Azure;

namespace VoicePasswordReset.Infrastructure.AcsCallAutomation;

public enum AcsOperationState
{
    InFlight,
    Succeeded,
    FailedRetryable,
    FailedTerminal
}

public sealed class AcsOperationFailedException(
    AcsOperationState state,
    int? serviceStatus = null,
    string? errorType = null) : Exception("An ACS operation failed or has an uncertain outcome.")
{
    public AcsOperationState State { get; } = state;
    public int? ServiceStatus { get; } = serviceStatus;
    public string? ErrorType { get; } = errorType;
}

public sealed class InMemoryAcsEventDeduplicator
{
    private static readonly TimeSpan Retention = TimeSpan.FromHours(24);
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();

    public InMemoryAcsEventDeduplicator() : this(TimeProvider.System) { }

    public InMemoryAcsEventDeduplicator(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    public async Task<bool> ExecuteAsync(
        string key,
        Func<CancellationToken, Task> operation,
        CancellationToken cancellationToken,
        string? blockedByKey = null)
    {
        Entry entry;
        bool owner;
        lock (_gate)
        {
            var cutoff = _timeProvider.GetUtcNow() - Retention;
            foreach (var oldKey in _entries
                .Where(pair => pair.Value.State != AcsOperationState.InFlight &&
                    pair.Value.UpdatedAt <= cutoff)
                .Select(pair => pair.Key).ToArray())
            {
                _entries.Remove(oldKey);
            }

            if (blockedByKey is not null && _entries.TryGetValue(blockedByKey, out entry!))
            {
                owner = false;
            }
            else if (!_entries.TryGetValue(key, out entry!) ||
                entry.State == AcsOperationState.FailedRetryable)
            {
                entry = new Entry(_timeProvider.GetUtcNow());
                _entries[key] = entry;
                owner = true;
            }
            else
            {
                owner = false;
            }
        }

        if (owner)
        {
            try
            {
                await operation(cancellationToken);
                Complete(entry, AcsOperationState.Succeeded, null, null);
            }
            catch (Exception exception)
            {
                var status = (exception as RequestFailedException)?.Status;
                var state = status == 429
                    ? AcsOperationState.FailedRetryable
                    : AcsOperationState.FailedTerminal;
                Complete(entry, state, status, exception.GetType().Name);
            }
        }

        var result = await entry.Completion.Task.WaitAsync(cancellationToken);
        if (result.State != AcsOperationState.Succeeded)
        {
            throw new AcsOperationFailedException(result.State, result.ServiceStatus, result.ErrorType);
        }

        return owner;
    }

    private void Complete(Entry entry, AcsOperationState state, int? status, string? errorType)
    {
        lock (_gate)
        {
            entry.State = state;
            entry.UpdatedAt = _timeProvider.GetUtcNow();
            entry.Completion.SetResult(new Result(state, status, errorType));
        }
    }

    private sealed class Entry(DateTimeOffset now)
    {
        public AcsOperationState State { get; set; } = AcsOperationState.InFlight;
        public DateTimeOffset UpdatedAt { get; set; } = now;
        public TaskCompletionSource<Result> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed record Result(AcsOperationState State, int? ServiceStatus, string? ErrorType);
}
