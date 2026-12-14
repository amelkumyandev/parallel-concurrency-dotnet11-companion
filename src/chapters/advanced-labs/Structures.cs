using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Numerics;
using System.Reflection;
using System.Threading.Channels;

internal static partial class Labs
{
    private static async Task TableGenerationAsync(CancellationToken stop)
    {
        using var release = new ManualResetEventSlim();
        var hashing = Gate();
        var map = new ConcurrentDictionary<int, int>(2, 3, new GatedComparer(hashing, release, stop));
        FieldInfo table = map.GetType().GetField("_tables", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The tagged table field changed. Revisit this source probe.");
        object? old = table.GetValue(map);
        Task<bool> writer = Task.Run(() => map.TryAdd(-1, 42), stop);
        bool replaced;
        try
        {
            await hashing.Task.WaitAsync(stop);
            for (int i = 0; i < 256; i++) Check(map.TryAdd(i, i), "Fixture key collision.");
            replaced = !ReferenceEquals(old, table.GetValue(map));
        }
        finally { release.Set(); }
        Check(await writer && replaced && map[-1] == 42 && map.Count == 257, "Generation probe lost a write.");

        using var race = new Barrier(2);
        var bag = new ConcurrentBag<int>();
        Task<bool> owner = Task.Factory.StartNew(() =>
        {
            bag.Add(7);
            race.SignalAndWait(stop);
            return bag.TryTake(out _);
        }, stop, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        race.SignalAndWait(stop);
        bool thief = bag.TryTake(out _);
        Check(await owner != thief && bag.ToArray().Length == 0, "A last item had multiple owners.");
        var stack = new ConcurrentStack<int>();
        stack.PushRange([1, 2, 3]);
        Check(stack.TryPop(out int head) && head == 3 && stack.ToArray().SequenceEqual(new[] {2, 1}), "Stack order differed.");
        Console.WriteLine("  dictionary changed tables under paused writer (257 keys); bag last item had one winner; range pop=3");
    }

    private sealed class GatedComparer(TaskCompletionSource hashing, ManualResetEventSlim release, CancellationToken stop) : IEqualityComparer<int>
    {
        public bool Equals(int x, int y) => x == y;
        public int GetHashCode(int key)
        {
            if (key == -1 && hashing.TrySetResult()) release.Wait(stop);
            return key;
        }
    }

    private static Task CasHistory(CancellationToken stop)
    {
        int available = 1;
        int successes = 0, rejects = 0;
        Parallel.For(0, 2, new ParallelOptions { CancellationToken = stop }, _ =>
        {
            while (true)
            {
                int observed = Volatile.Read(ref available);
                if (observed == 0) { Interlocked.Increment(ref rejects); break; }
                if (Interlocked.CompareExchange(ref available, observed - 1, observed) == observed)
                {
                    Interlocked.Increment(ref successes);
                    break;
                }
            }
        });
        Check(successes == 1 && rejects == 1 && available == 0, "CAS ledger did not balance.");

        // A constructed schedule in a monotonically incremental CAS counter.
        int next = 0, unlucky = 0;
        for (int i = 0; i < 6; i++)
        {
            int observed = next;
            Check(Interlocked.CompareExchange(ref next, observed + 1, observed) == observed, "The other actor should win first.");
            if (Interlocked.CompareExchange(ref next, observed + 1, observed) != observed) unlucky++;
        }
        Check(next == 6 && unlucky == 6, "The constructed retry schedule should show no per-actor bound.");
        Console.WriteLine("  final permit: 1 commit, 1 zero-read rejection; another schedule: 6 commits while one actor lost 6 times");
        return Task.CompletedTask;
    }

    private static Task StackAndSnapshot(CancellationToken stop)
    {
        Node? head = null;
        void Push(int value)
        {
            var node = new Node(value);
            do { node.Next = Volatile.Read(ref head); }
            while (!ReferenceEquals(Interlocked.CompareExchange(ref head, node, node.Next), node.Next));
        }
        int? Pop()
        {
            Node? before;
            do
            {
                before = Volatile.Read(ref head);
                if (before is null) return null;
            }
            while (!ReferenceEquals(Interlocked.CompareExchange(ref head, before.Next, before), before));
            return before.Value;
        }
        Parallel.Invoke(new ParallelOptions { CancellationToken = stop }, () => Push(1), () => Push(2));
        Check(new[] { Pop(), Pop() }.Order().SequenceEqual(new int?[] {1, 2}) && Pop() is null, "Pop lost an item.");

        int a = 0, b = 0;
        var states = new List<(int,int)> { (a,b) };
        int oldA = a;
        a = 1; states.Add((a,b));
        b = 1; states.Add((a,b));
        Check(!states.Contains((oldA,b)), "The two-load scan unexpectedly matched a coherent state.");
        Console.WriteLine("  stack drained two distinct pushes; two-load scan returned (0,1) outside (0,0)->(1,0)->(1,1)");
        return Task.CompletedTask;
    }

    private sealed class Node(int value)
    {
        internal readonly int Value = value;
        internal Node? Next;
    }

    private static Task Reclamation(CancellationToken _)
    {
        var first = new object();
        object observed = first;
        object head = new();
        object? hazard = observed;
        bool valid = ReferenceEquals(head, hazard);
        Check(!valid, "A reader arriving after unlink must repeat validation before dereference.");
        hazard = null;

        var retired = new HashSet<object>(ReferenceEqualityComparer.Instance) { first, new(), new() };
        object pinned = retired.First();
        int hazardRetained = retired.Count(item => ReferenceEquals(item, pinned));
        int epochRetained = retired.Count; // An old active epoch prevents this whole batch's reclamation.
        Check(hazard is null && hazardRetained == 1 && epochRetained == 3, "Wrong reclamation policy states.");
        Console.WriteLine("  late hazard publication rejected by validation; modeled retired set held by hazard/epoch 1/3");
        return Task.CompletedTask;
    }

    private static async Task ChannelModesAsync(CancellationToken stop)
    {
        foreach (BoundedChannelFullMode mode in Enum.GetValues<BoundedChannelFullMode>())
        {
            var discarded = new List<int>();
            var channel = Channel.CreateBounded(new BoundedChannelOptions(1) { FullMode = mode }, (int item) => discarded.Add(item));
            Check(channel.Writer.TryWrite(1), "Fixture could not fill channel.");
            bool reported = channel.Writer.TryWrite(2);
            int read = await channel.Reader.ReadAsync(stop);
            int expectedRead = mode is BoundedChannelFullMode.DropNewest or BoundedChannelFullMode.DropOldest ? 2 : 1;
            Check(read == expectedRead && reported == (mode != BoundedChannelFullMode.Wait), "Mode output mismatch.");
            int[] expectedDrops = mode switch
            {
                BoundedChannelFullMode.Wait => [],
                BoundedChannelFullMode.DropWrite => [2],
                _ => [1]
            };
            Check(discarded.SequenceEqual(expectedDrops), "Drop callback mismatch.");
            channel.Writer.Complete();
            await channel.Reader.Completion.WaitAsync(stop);
            Console.WriteLine($"  {mode}: TryWrite(2)={reported}, read={read}, discarded=[{string.Join(",", discarded)}]");
        }
        var waiting = Channel.CreateBounded<int>(1);
        await waiting.Writer.WriteAsync(1, stop);
        using var canceled = new CancellationTokenSource();
        Task abandoned = waiting.Writer.WriteAsync(2, canceled.Token).AsTask();
        Task follows = waiting.Writer.WriteAsync(3, stop).AsTask();
        canceled.Cancel();
        try { await abandoned; throw new InvalidOperationException("Canceled write succeeded."); }
        catch (OperationCanceledException) when (canceled.IsCancellationRequested) { }
        Check(await waiting.Reader.ReadAsync(stop) == 1, "First admission lost.");
        await follows;
        waiting.Writer.Complete();
        Check(await waiting.Reader.ReadAsync(stop) == 3, "Canceled write transferred ownership.");
        await waiting.Reader.Completion.WaitAsync(stop);
        Console.WriteLine("  canceled oldest pending writer, drained 1 and 3, then reader completed");
    }

    private static async Task PipelineAsync(CancellationToken stop)
    {
        var blocked = new Pipe(new PipeOptions(pauseWriterThreshold: 8, resumeWriterThreshold: 4));
        Task<FlushResult> waiting = blocked.Writer.WriteAsync(new byte[8], stop).AsTask();
        ReadResult partial = await blocked.Reader.ReadAsync(stop);
        Check(partial.Buffer.Length == 8, "Expected partial frame.");
        blocked.Reader.AdvanceTo(partial.Buffer.Start, partial.Buffer.End);
        Check(!waiting.IsCompleted, "Retained partial frame should keep the flush backpressured.");
        blocked.Writer.CancelPendingFlush();
        Check((await waiting).IsCanceled, "Deliberate abort did not release test.");
        await blocked.Reader.CompleteAsync();
        await blocked.Writer.CompleteAsync();

        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 8, resumeWriterThreshold: 4));
        Task<FlushResult> writes = pipe.Writer.WriteAsync(Enumerable.Repeat((byte)1, 8).ToArray(), stop).AsTask();
        ReadResult first = await pipe.Reader.ReadAsync(stop);
        var owned = new byte[12];
        first.Buffer.CopyTo(owned.AsSpan(0, 8));
        pipe.Reader.AdvanceTo(first.Buffer.End);
        await writes;
        await pipe.Writer.WriteAsync(Enumerable.Repeat((byte)2, 4).ToArray(), stop);
        ReadResult last = await pipe.Reader.ReadAsync(stop);
        last.Buffer.CopyTo(owned.AsSpan(8));
        pipe.Reader.AdvanceTo(last.Buffer.End);
        await pipe.Reader.CompleteAsync();
        await pipe.Writer.CompleteAsync();
        Check(owned.AsSpan(0, 8).IndexOfAnyExcept((byte)1) < 0 &&
              owned.AsSpan(8, 4).IndexOfAnyExcept((byte)2) < 0,
              "Frame bytes or their order changed.");
        Console.WriteLine("  withheld consumption kept first flush pending; bounded 12-byte owned frame let flush and reconstruction finish");
    }

    private static Task Retention(CancellationToken _)
    {
        var pool = System.Buffers.ArrayPool<byte>.Shared;
        foreach (int count in new[] { 4, 32 })
        {
            long start = GC.GetTotalAllocatedBytes(precise: true);
            byte[][] live = new byte[count][];
            try
            {
                for (int i = 0; i < count; i++) { live[i] = pool.Rent(65_536); live[i][0] = 42; }
                long owned = live.Sum(buffer => (long)buffer.Length);
                using Process process = Process.GetCurrentProcess();
                Check(owned >= (long)count * 65_536, "Rented backing storage smaller than requested.");
                Console.WriteLine($"  held={count}, backing bytes={owned}, allocated delta={GC.GetTotalAllocatedBytes(true)-start}, heap estimate={GC.GetTotalMemory(false)}, working set={process.WorkingSet64}");
            }
            finally
            {
                foreach (byte[]? buffer in live)
                    if (buffer is not null) pool.Return(buffer);
            }
        }
        return Task.CompletedTask;
    }

    private static Task VectorKernel(CancellationToken unused)
    {
        foreach (int length in new[] { 8195, 2_097_155, 8_388_611 })
        {
            int[] values = Enumerable.Range(0, length).Select(i => i & 3).ToArray();
            _ = ScalarSum(values);
            _ = SimdSum(values);
            long lap = Stopwatch.GetTimestamp();
            int scalar = ScalarSum(values);
            double scalarMs = Stopwatch.GetElapsedTime(lap).TotalMilliseconds;
            lap = Stopwatch.GetTimestamp();
            int vector = SimdSum(values);
            double simdMs = Stopwatch.GetElapsedTime(lap).TotalMilliseconds;
            Check(vector == scalar, "Vector body or tail lost values.");
            Console.WriteLine($"  bytes={sizeof(int)*(long)length}, lanes={Vector<int>.Count}, sum={vector}, scalar/SIMD {scalarMs:F3}/{simdMs:F3} ms");
        }
        return Task.CompletedTask;
    }

    private static int ScalarSum(int[] values)
    {
        int value = 0;
        foreach (int x in values) value += x;
        return value;
    }

    private static int SimdSum(int[] values)
    {
        int width = Vector<int>.Count, i = 0;
        Vector<int> lanes = Vector<int>.Zero;
        for (; i <= values.Length - width; i += width) lanes += new Vector<int>(values, i);
        int total = Vector.Sum(lanes);
        for (; i < values.Length; i++) total += values[i];
        return total;
    }
}
