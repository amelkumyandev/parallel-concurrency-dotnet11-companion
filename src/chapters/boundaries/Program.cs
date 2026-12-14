using System.Collections.Concurrent;
using System.Threading.Channels;
using System.Threading.Tasks.Sources;

using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(30));
var stop = budget.Token;
Console.WriteLine($".NET {Environment.Version}");
await FlowAsync(stop);
await JoinAsync(stop);
VersionReuse();
await ObserverAsync(stop);
Reduction();
Eviction();
CompareExchange();
await DropAsync(stop);

static void Require(bool valid)
{
    if (!valid) throw new InvalidOperationException("Boundary check failed.");
}

// A context carries the reference. It need not clone the referenced object.
static async Task FlowAsync(CancellationToken stop)
{
    var ambient = new AsyncLocal<List<int>?> { Value = [1] };
    List<int> parent = ambient.Value!;
    await Task.Run(() =>
    {
        Require(ReferenceEquals(parent, ambient.Value));
        ambient.Value!.Add(2);
        ambient.Value = [3];
    }, stop);
    Require(ReferenceEquals(parent, ambient.Value) && parent.SequenceEqual([1, 2]));
    Task<bool> omitted;
    using (ExecutionContext.SuppressFlow())
        omitted = Task.Run(() => ambient.Value is null, stop);
    Require(await omitted);
    Console.WriteLine("07 parent=[1,2] child rebound=[3] suppressed=empty");
}

// A failure, a cancellation and a sibling that is still running.
static async Task JoinAsync(CancellationToken stop)
{
    var sibling = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var joined = Task.WhenAll(Task.FromException(new FormatException()),
        Task.FromCanceled(new CancellationToken(true)), sibling.Task);
    Require(!joined.IsCompleted);
    sibling.SetException(new ArithmeticException());
    try { await joined.WaitAsync(stop); }
    catch (Exception ex) when (ex is FormatException or ArithmeticException) { }
    var errors = joined.Exception!.InnerExceptions;
    Require(joined.IsFaulted && errors.Count == 2 && errors.Any(x => x is FormatException)
        && errors.Any(x => x is ArithmeticException));
    Console.WriteLine("13 join before sibling=pending final=Faulted faults=2");
}

// Use each result once. Inspect the core's short version, never an old ValueTask.
static void VersionReuse()
{
    var core = new ManualResetValueTaskSourceCore<int>();
    short original = core.Version;
    int resets = 0;
    do
    {
        short current = core.Version;
        core.SetResult(resets);
        Require(core.GetResult(current) == resets);
        core.Reset();
        resets++;
    } while (core.Version != original && resets <= 65536);
    Require(resets == 65536 && core.Version == original);
    Console.WriteLine($"14 first repeated core version after {resets} resets");
}

// An observer leaves. A separate owner must still observe the late failure.
static async Task ObserverAsync(CancellationToken stop)
{
    var source = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
    using var caller = new CancellationTokenSource();
    Task<int> observation = source.Task.WaitAsync(caller.Token);
    caller.Cancel();
    try { await observation; }
    catch (OperationCanceledException ex) when (ex.CancellationToken == caller.Token) { }
    Require(observation.IsCanceled && !source.Task.IsCompleted);
    source.SetException(new IOException("late failure"));
    try { await source.Task.WaitAsync(stop); }
    catch (IOException) { }
    Require(source.Task.IsFaulted);
    Console.WriteLine("15 observer=Canceled operation=pending then Faulted owner observed IOException");
}

// Fix the inputs and the merge tree independently from the order of execution.
static void Reduction()
{
    double[] x = [1e16, -1e16, 1.0];
    double left = (x[0] + x[1]) + x[2];
    double right = x[0] + (x[1] + x[2]);
    Require(left == 1 && right == 0);
    Console.WriteLine($"17 left={left} right={right} input order unchanged");
}

// A record's default equality includes its fields. Key-value removal uses value equality.
static void Eviction()
{
    bool Remove(Entry replacement)
    {
        var map = new ConcurrentDictionary<string, Entry>();
        Entry saved = new("ready", 1);
        map["k"] = saved;
        map["k"] = replacement;
        Require(!ReferenceEquals(saved, replacement));
        bool removed = map.TryRemove(new KeyValuePair<string, Entry>("k", saved));
        Require(removed ? map.IsEmpty : ReferenceEquals(map["k"], replacement));
        return removed;
    }
    bool equal = Remove(new Entry("ready", 1));
    bool fresh = Remove(new Entry("ready", 2));
    Require(equal && !fresh);
    Console.WriteLine($"18 late removal equal replacement={equal} new generation={fresh}");
}

// A deterministic interleaving. The counter returns to its old value.
static void CompareExchange()
{
    int state = 7;
    int observed = Volatile.Read(ref state);
    Interlocked.Exchange(ref state, 8);
    Interlocked.Exchange(ref state, 7);
    bool numeric = Interlocked.CompareExchange(ref state, 9, observed) == observed;
    var saved = new Entry("ready", 1);
    var current = saved;
    Interlocked.Exchange(ref current, new Entry("busy", 2));
    var replacement = new Entry("ready", 1);
    Interlocked.Exchange(ref current, replacement);
    var before = Interlocked.CompareExchange(ref current, new Entry("done", 3), saved);
    Require(numeric && before == saved && !ReferenceEquals(before, saved)
        && ReferenceEquals(current, replacement));
    Console.WriteLine("20 numeric CAS succeeded after 7-8-7; reference CAS rejected equal replacement");
}

static async Task DropAsync(CancellationToken stop)
{
    foreach (var mode in Enum.GetValues<BoundedChannelFullMode>())
    {
        var released = new List<int>();
        var evicted = new List<int>();
        var queue = Channel.CreateBounded<Lease>(new BoundedChannelOptions(2) { FullMode = mode },
            item => { evicted.Add(item.Id); item.Dispose(); });
        for (int id = 1; id <= 3; id++)
        {
            var lease = new Lease(id, released);
            if (!queue.Writer.TryWrite(lease))
            {
                lease.Dispose();
                Require(mode == BoundedChannelFullMode.Wait && id == 3);
            }
        }
        queue.Writer.Complete();
        var read = new List<int>();
        await foreach (var lease in queue.Reader.ReadAllAsync(stop))
        {
            using (lease) read.Add(lease.Id);
        }
        int[] expected = mode switch
        {
            BoundedChannelFullMode.DropNewest => [1, 3],
            BoundedChannelFullMode.DropOldest => [2, 3],
            _ => [1, 2]
        };
        Require(read.SequenceEqual(expected) && released.Order().SequenceEqual([1, 2, 3]));
        Require(evicted.SequenceEqual(mode == BoundedChannelFullMode.Wait
            ? Array.Empty<int>() : new[] { 6 - expected.Sum() }));
        Console.WriteLine($"23 {mode} read=[{string.Join(",", read)}] dropped=[{string.Join(",", evicted)}] releases=3");
    }
}

sealed record Entry(string State, int Generation);
sealed class Lease(int id, List<int> released) : IDisposable
{
    private readonly System.Buffers.IMemoryOwner<byte> owner = System.Buffers.MemoryPool<byte>.Shared.Rent(1);
    public int Id => id;
    public void Dispose()
    {
        if (released.Contains(id)) throw new InvalidOperationException("Double release.");
        released.Add(id);
        owner.Dispose();
    }
}
