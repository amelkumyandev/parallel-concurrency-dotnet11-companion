using System.Collections.Immutable;

using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(15));
CancellationToken stop = watchdog.Token;
await RunStoreAsync(stop);
await RunFanOutAsync(stop);

static async Task RunStoreAsync(CancellationToken stop)
{
    var store = new SnapshotStore();
    Snapshot held = store.Read();
    var readerReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var publication = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    Task retainedReader = Task.Run(async () =>
    {
        int first = held.Debits["A"];
        readerReady.SetResult();
        await publication.Task.WaitAsync(stop);
        Require(first + held.Credits["B"] == 10 && held.Version == 0, "Snapshot was changed by another writer.");
    }, stop);
    try
    {
        await readerReady.Task.WaitAsync(stop);
        store.Transfer(10);
        Snapshot current = store.Read();

        // The sequential arithmetic result is the baseline for this input.
        Require(current.Version == 1 && current.Debits["A"] == 0 && current.Credits["B"] == 10,
            "Current generation must reflect the entire transfer.");
        Require(held.Debits["A"] + current.Credits["B"] == 20, "Mixed generations should expose the bad observation.");
    }
    finally
    {
        publication.TrySetResult();
        await retainedReader.WaitAsync(stop);
    }
    Console.WriteLine("Snapshots: held version 0 and published version 1 both conserve 10; mixing versions gives 20.");
}

static async Task RunFanOutAsync(CancellationToken stop)
{
    using var request = CancellationTokenSource.CreateLinkedTokenSource(stop);
    using var attempts = new SemaphoreSlim(2, 2);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var full = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    int active = 0, started = 0, retried = 0;
    var retry = new RetryBudget(1);

    async Task<Outcome> ChildAsync(string name, CancellationToken lifetime)
    {
        try
        {
            while (true)
            {
                await attempts.WaitAsync(lifetime);
                int live = Interlocked.Increment(ref active);
                if (live == 2)
                    full.TrySetResult();
                Interlocked.Increment(ref started);
                try
                {
                    if (name == "optional")
                        await Task.Delay(Timeout.Infinite, lifetime);
                    await release.Task.WaitAsync(lifetime);
                    if (name == "cache" && Interlocked.Increment(ref retried) == 1)
                        throw new TransientException();
                    if (name == "broken")
                        return new ChildFailed(name);
                    return new Produced(name);
                }
                catch (TransientException)
                {
                    if (!retry.TryUse())
                        return new ChildFailed(name);
                }
                finally
                {
                    Interlocked.Decrement(ref active);
                    attempts.Release();
                }
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            return new ChildTimedOut(name);
        }
    }

    Task<Outcome>[] children =
    [
        ChildAsync("optional", request.Token),
        ChildAsync("primary", stop),
        ChildAsync("cache", stop),
        ChildAsync("broken", stop)
    ];
    Outcome[] results;
    try
    {
        await full.Task.WaitAsync(stop);
        Require(Volatile.Read(ref active) == 2 && attempts.CurrentCount == 0, "Attempt budget accounting failed.");
        request.Cancel(); // Inject a cooperative sub-deadline without relying on timer precision.
        release.SetResult();
    }
    finally
    {
        request.Cancel();
        release.TrySetResult();
        results = await Task.WhenAll(children).WaitAsync(stop);
    }
    Require(results.Select(Describe).SequenceEqual(new[] { "timed-out", "value", "value", "failed" }) &&
        started == 5 && retried == 2 && active == 0 && attempts.CurrentCount == 2,
        "Attempt/status ledger did not balance.");
    Console.WriteLine("Fan-out: 2 values, 1 timed-out, 1 failed; 5 attempts, 1 retry; all permits returned.");
}

static string Describe(Outcome result) => result switch
{
    Produced => "value",
    ChildTimedOut => "timed-out",
    ChildFailed => "failed",
};

static void Require(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

sealed record Snapshot(long Version, ImmutableDictionary<string, int> Debits, ImmutableDictionary<string, int> Credits);
union Outcome(Produced, ChildTimedOut, ChildFailed);
sealed record Produced(string Name);
sealed record ChildTimedOut(string Name);
sealed record ChildFailed(string Name);
sealed class TransientException : Exception;

sealed class SnapshotStore
{
    private readonly Lock _writer = new();
    private Snapshot _current = new(0, ImmutableDictionary<string, int>.Empty.Add("A", 10),
        ImmutableDictionary<string, int>.Empty.Add("B", 0));

    public Snapshot Read() => Volatile.Read(ref _current);

    public void Transfer(int amount)
    {
        lock (_writer)
        {
            Snapshot old = _current;
            if (amount <= 0 || amount > old.Debits["A"])
                throw new ArgumentOutOfRangeException(nameof(amount));
            var next = new Snapshot(old.Version + 1,
                old.Debits.SetItem("A", old.Debits["A"] - amount),
                old.Credits.SetItem("B", checked(old.Credits["B"] + amount)));
            Volatile.Write(ref _current, next);
        }
    }
}

sealed class RetryBudget(int limit)
{
    private int _remaining = limit;

    public bool TryUse()
    {
        int count;
        do
        {
            count = Volatile.Read(ref _remaining);
            if (count == 0)
                return false;
        } while (Interlocked.CompareExchange(ref _remaining, count - 1, count) != count);
        return true;
    }
}
