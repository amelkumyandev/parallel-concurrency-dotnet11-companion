using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

internal static partial class Labs
{
    private static void LockTransfer()
    {
        var left = new Account(1, 1_000);
        var right = new Account(2, 1_000);
        Parallel.Invoke(
            () => { for (int i = 0; i < 500; i++) Transfer(left, right); },
            () => { for (int i = 0; i < 500; i++) Transfer(right, left); });
        Check(left.Balance == 1_000 && right.Balance == 1_000, "Transfer conservation failed.");
        Console.WriteLine("  Opposite transfers terminate; balances return to 1,000 each.");
    }

    private sealed class Account(int id, int initial)
    {
        public int Id { get; } = id;
        public int Balance { get; set; } = initial;
        public Lock Gate { get; } = new();
    }

    private static void Transfer(Account source, Account destination)
    {
        var first = source.Id < destination.Id ? source : destination;
        var second = source.Id < destination.Id ? destination : source;
        lock (first.Gate)
        lock (second.Gate)
        {
            Check(source.Balance > 0, "Unexpected insufficient funds.");
            source.Balance--;
            destination.Balance++;
        }
    }

    private static async Task SemaphoreAsync(CancellationToken token)
    {
        using var permits = new SemaphoreSlim(1, 1);
        using var abandoned = CancellationTokenSource.CreateLinkedTokenSource(token);
        await permits.WaitAsync(token);
        Task cancelled = permits.WaitAsync(abandoned.Token);
        Task successor = permits.WaitAsync(token);
        Check(!cancelled.IsCompleted && !successor.IsCompleted, "A second permit was minted.");
        abandoned.Cancel();
        await MustCancelAsync(cancelled, abandoned.Token);
        permits.Release();
        await successor;
        Check(permits.CurrentCount == 0, "The successor owns the permit.");
        permits.Release();
        Check(permits.CurrentCount == 1, "The permit did not return.");
        Console.WriteLine("  Cancelled waiter releases nothing; successor acquires one permit.");
    }

    private static void WaitGraph()
    {
        var waits = new Dictionary<string, string> { ["A"] = "B", ["B"] = "C", ["C"] = "A" };
        Check(HasCycle(waits, "A"), "Failed to find the three-party cycle.");
        waits.Remove("C");
        Check(!HasCycle(waits, "A"), "Removing the last dependency must break the cycle.");
        Console.WriteLine("  A → B → C → A forms a cycle; A → B → C does not.");
    }

    private static bool HasCycle(Dictionary<string, string> waits, string start)
    {
        var seen = new HashSet<string>();
        while (waits.TryGetValue(start, out string? next))
        {
            if (!seen.Add(start))
                return true;
            start = next;
        }
        return false;
    }

    private static async Task LoweringAsync(CancellationToken token)
    {
        MethodInfo method = typeof(Labs).GetMethod(nameof(FinishAsync), BindingFlags.NonPublic | BindingFlags.Static)!;
        Type machine = method.GetCustomAttribute<AsyncStateMachineAttribute>()!.StateMachineType;
        Check(typeof(IAsyncStateMachine).IsAssignableFrom(machine), "Missing IAsyncStateMachine implementation.");
        Check(machine.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Any(field => field.FieldType == typeof(AsyncTaskMethodBuilder<int>)), "Missing generated builder field.");
        Task<int> ready = FinishAsync(Task.CompletedTask, token);
        Check(ready.IsCompletedSuccessfully && ready.Result == 42, "Completed await should finish inline here.");
        var gate = Gate();
        Task<int> suspended = FinishAsync(gate.Task, token);
        Check(!suspended.IsCompleted, "A pending gate should suspend the state machine.");
        gate.SetResult();
        Check(await suspended == 42, "The state machine lost its local.");
        Console.WriteLine("  Generated builder present; completed and suspended awaits both return 42.");
    }

    private static async Task<int> FinishAsync(Task input, CancellationToken token)
    {
        int prefix = 17;
        await input.WaitAsync(token).ConfigureAwait(false);
        return prefix + 25;
    }

    private static async Task StreamLifetimeAsync(CancellationToken token)
    {
        int closed = 0;
        await foreach (int result in Items(() => closed++, token))
        {
            Check(result == 1, "Wrong first item.");
            break;
        }
        Check(closed == 1, "Early break failed to dispose the iterator.");

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        await using (var iterator = Items(() => closed++).GetAsyncEnumerator(stop.Token))
        {
            Check(await iterator.MoveNextAsync(), "Missing first item.");
            Task<bool> pending = iterator.MoveNextAsync().AsTask();
            Check(!pending.IsCompleted, "Second move should wait.");
            stop.Cancel();
            await MustCancelAsync(pending, stop.Token);
        }
        Check(closed == 2, "Cancellation failed to dispose the iterator.");
        Console.WriteLine("  Early break and a cancelled pending move each ran cleanup once.");
    }

    private static async IAsyncEnumerable<int> Items(Action close,
        [EnumeratorCancellation] CancellationToken token = default)
    {
        try
        {
            yield return 1;
            await Task.Delay(Timeout.Infinite, token);
            yield return 2;
        }
        finally
        {
            close();
        }
    }

    private static void Partitions()
    {
        int[] input = Enumerable.Range(0, 257).ToArray();
        long[] results = new long[input.Length];
        Parallel.ForEach(Partitioner.Create(0, input.Length, 32), range =>
        {
            for (int i = range.Item1; i < range.Item2; i++)
                results[i] = (long)input[i] * input[i];
        });
        var ordered = input.AsParallel().AsOrdered().WithDegreeOfParallelism(3)
            .Select(x => (long)x * x).ToArray();
        var sequential = input.Select(x => (long)x * x);
        Check(results.SequenceEqual(sequential) && ordered.SequenceEqual(results), "Partition or ordering mismatch.");
        Console.WriteLine("  Range loop and ordered PLINQ match every one of 257 positions.");
    }

    private static void Scan()
    {
        int[] input = [2, 7, 1, 5, 4, 3, 6];
        const int width = 3;
        var result = new int[input.Length];
        var totals = new int[(input.Length + width - 1) / width];
        Parallel.For(0, totals.Length, block =>
        {
            int sum = 0;
            int end = Math.Min(input.Length, (block + 1) * width);
            for (int i = block * width; i < end; i++)
                result[i] = sum += input[i];
            totals[block] = sum;
        });

        int offset = 0;
        for (int block = 0; block < totals.Length; block++)
        {
            int next = offset + totals[block];
            totals[block] = offset;
            offset = next;
        }

        Parallel.For(0, totals.Length, block =>
        {
            int end = Math.Min(input.Length, (block + 1) * width);
            for (int i = block * width; i < end; i++)
                result[i] += totals[block];
        });
        Check(result.SequenceEqual(new[] { 2, 9, 10, 15, 19, 22, 28 }), "Prefix scan mismatch.");
        Console.WriteLine("  Inclusive prefixes 2,9,10,15,19,22,28.");
    }

    private static async Task SingleFlightAsync(CancellationToken token)
    {
        var cache = new ConcurrentDictionary<string, Lazy<Task<int>>>();
        var ready = Gate();
        int starts = 0;
        async Task<int> LoadAsync()
        {
            Interlocked.Increment(ref starts);
            await ready.Task.WaitAsync(token);
            return 42;
        }

        Task<int> Get(string key) => cache.GetOrAdd(key, _ =>
            new Lazy<Task<int>>(LoadAsync, LazyThreadSafetyMode.ExecutionAndPublication)).Value;

        using var waiter = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task<int> shared = Get("sensor");
        Task<int> abandoned = shared.WaitAsync(waiter.Token);
        Task<int> second = Get("sensor");
        waiter.Cancel();
        await MustCancelAsync(abandoned, waiter.Token);
        Check(ReferenceEquals(shared, second) && starts == 1 && !shared.IsCompleted,
            "Wait cancellation changed the shared load.");
        ready.SetResult();
        Check(await second == 42, "Shared load failed.");
        Console.WriteLine("  One load; cancelling one observer did not cancel the other.");
    }

    private static async Task ChannelAsync(CancellationToken token)
    {
        var channel = Channel.CreateBounded<int>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false
        });
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token);
        Check(channel.Writer.TryWrite(1), "First value should occupy the slot.");
        Task pending = channel.Writer.WriteAsync(2, cancelled.Token).AsTask();
        Task eligible = channel.Writer.WriteAsync(3, token).AsTask();
        Check(!pending.IsCompleted && !eligible.IsCompleted, "Full channel did not postpone writers.");
        cancelled.Cancel();
        await MustCancelAsync(pending, cancelled.Token);
        Check(await channel.Reader.ReadAsync(token) == 1, "Buffered value should be first.");
        await eligible;
        channel.Writer.Complete();
        Check(!channel.Reader.Completion.IsCompleted, "One accepted value remains.");
        Check(await channel.Reader.ReadAsync(token) == 3, "Cancelled write was committed.");
        await channel.Reader.Completion;
        Console.WriteLine("  Cancelled write 2 never appeared; reader drained 1,3 before completion.");
    }
}
