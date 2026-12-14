using System.Collections.Concurrent;
using System.Threading.Tasks.Sources;

internal static partial class Labs
{
    private static async Task LocksAsync(CancellationToken stop)
    {
        var gate = new object();
        var entered = Gate();
        var release = Gate();
        var checkedGate = Gate();
        var trace = new ConcurrentQueue<string>();
        Task first = Task.Factory.StartNew(() =>
        {
            lock (gate)
            {
                lock (gate) trace.Enqueue("owner reacquired");
                entered.SetResult();
                release.Task.Wait(stop);
                trace.Enqueue("owner releasing");
            }
        }, stop, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await entered.Task.WaitAsync(stop);
        Task second = Task.Factory.StartNew(() =>
        {
            bool got = Monitor.TryEnter(gate);
            if (got) Monitor.Exit(gate);
            Check(!got, "A second thread entered while the owner still held the monitor.");
            trace.Enqueue("contender denied");
            checkedGate.SetResult();
            lock (gate) trace.Enqueue("contender entered");
        }, stop, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try { await checkedGate.Task.WaitAsync(stop); }
        finally { release.TrySetResult(); }
        await Task.WhenAll(first, second);
        Check(trace.SequenceEqual(new[] { "owner reacquired", "contender denied", "owner releasing", "contender entered" }), "Wrong lock history.");
        Console.WriteLine("  " + string.Join(" -> ", trace));
    }

    private static async Task SignalsAsync(CancellationToken stop)
    {
        var monitor = new object();
        bool item = false;
        var firstWait = Gate();
        var repeatedWait = Gate();
        Task waiter = Task.Factory.StartNew(() =>
        {
            lock (monitor)
            {
                firstWait.SetResult();
                while (!item)
                {
                    Check(Monitor.Wait(monitor, TimeSpan.FromSeconds(4)), "Condition wait expired.");
                    if (!item) repeatedWait.TrySetResult();
                }
                item = false;
            }
        }, stop, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await firstWait.Task.WaitAsync(stop);
        lock (monitor)
        {
            item = true;
            Monitor.Pulse(monitor);
            item = false; // The publishing thread consumes it before releasing the gate.
        }
        await repeatedWait.Task.WaitAsync(stop);
        lock (monitor) { item = true; Monitor.Pulse(monitor); }
        await waiter;

        using var phase = new Barrier(2);
        Task participant = Task.Run(() =>
        {
            phase.SignalAndWait(stop);
            phase.SignalAndWait(stop);
        }, stop);
        phase.SignalAndWait(stop);
        phase.SignalAndWait(stop);
        await participant;
        Check(phase.CurrentPhaseNumber == 2, "A phase admitted an extra arrival.");
        Console.WriteLine("  first pulse required a second wait; barrier completed two distinct generations");
    }

    private static Task WaitGraph(CancellationToken _)
    {
        // Banker-style reduction for two one-unit requests. The third actor can
        // finish independently and release one extra unit of the second resource.
        static int Resolve(bool outsideCanRelease)
        {
            int[] free = [0,0];
            int[][] holds = [[1,0],[0,1],[0,1]];
            int[][] needs = [[0,1],[1,0],outsideCanRelease ? [0,0] : [1,0]];
            var finished = new bool[3];
            bool changed;
            do
            {
                changed = false;
                for (int actor = 0; actor < finished.Length; actor++)
                {
                    if (finished[actor] || needs[actor][0] > free[0] || needs[actor][1] > free[1]) continue;
                    finished[actor] = changed = true;
                    free[0] += holds[actor][0];
                    free[1] += holds[actor][1];
                }
            } while (changed);
            return finished.Count(x => x);
        }
        Check(Resolve(false) == 0 && Resolve(true) == 3, "Resource graph reduction incorrect.");
        Console.WriteLine("  same two-actor cycle, zero completions without outside release, three with it");
        return Task.CompletedTask;
    }

    private static async Task SchedulerAsync(CancellationToken _)
    {
        var scheduler = new InlineLabScheduler();
        int runs = 0;
        Task parent = Task.Factory.StartNew(() =>
        {
            Task child = Task.Factory.StartNew(() => runs++, CancellationToken.None, TaskCreationOptions.None, scheduler);
            child.Wait(); // Infinite wait allows this scheduler to consider legal inlining.
        }, CancellationToken.None, TaskCreationOptions.None, scheduler);
        scheduler.Drain();
        await parent;
        Check(runs == 1 && scheduler.Reclaimed == 1, "Queued task should have executed exactly once.");

        Task join = Task.WhenAll(Task.FromException(new ArgumentException()), Task.FromException(new FormatException()));
        try { await join; }
        catch (Exception e) when (e is ArgumentException or FormatException)
        {
            Check(join.Exception?.InnerExceptions.Count == 2, "The joined task should retain both faults.");
            Console.WriteLine($"  inline removed queued child, runs={runs}; await observed {e.GetType().Name}, joined faults=2");
        }
    }

    private sealed class InlineLabScheduler : TaskScheduler
    {
        private readonly List<Task> _queue = [];
        private readonly int _owner = Environment.CurrentManagedThreadId;
        private bool _draining;
        internal int Reclaimed { get; private set; }
        protected override IEnumerable<Task> GetScheduledTasks() => _queue.ToArray();
        protected override void QueueTask(Task task)
        {
            Check(Environment.CurrentManagedThreadId == _owner, "Teaching scheduler only accepts owner submissions.");
            _queue.Add(task);
        }
        protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued)
        {
            if (!_draining || Environment.CurrentManagedThreadId != _owner) return false;
            if (taskWasPreviouslyQueued)
            {
                if (!_queue.Remove(task)) return false;
                Reclaimed++;
            }
            return TryExecuteTask(task);
        }
        internal void Drain()
        {
            _draining = true;
            try
            {
                while (_queue.Count > 0)
                {
                    Task task = _queue[0];
                    _queue.RemoveAt(0);
                    TryExecuteTask(task);
                }
            }
            finally { _draining = false; }
        }
    }

    private static async Task PooledAwaitable(CancellationToken unused)
    {
        var source = new TeachingSource();
        ValueTask<int> first = source.Next();
        async Task<int> ObserveAsync() => await first;
        Task<int> reader = ObserveAsync();
        Check(!reader.IsCompleted, "Observation did not register against pending version.");
        source.Complete(17);
        Check(await reader == 17, "Lost registered continuation.");
        ValueTask<int> next = source.Next();
        bool stale = false;
        try { _ = first.IsCompleted; }
        catch (InvalidOperationException) { stale = true; }
        source.Complete(25);
        Check(stale && await next == 25, "Version check or reuse failed.");
        Console.WriteLine("  pending registration -> 17 -> reset -> old token rejected -> 25");
    }

    private sealed class TeachingSource : IValueTaskSource<int>
    {
        private ManualResetValueTaskSourceCore<int> _core = new() { RunContinuationsAsynchronously = true };
        internal ValueTask<int> Next() { _core.Reset(); return new ValueTask<int>(this, _core.Version); }
        internal void Complete(int result) => _core.SetResult(result);
        public int GetResult(short token) => _core.GetResult(token);
        public ValueTaskSourceStatus GetStatus(short token) => _core.GetStatus(token);
        public void OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags) =>
            _core.OnCompleted(continuation, state, token, flags);
    }

    private static async Task CancellationAsync(CancellationToken stop)
    {
        using var source = new CancellationTokenSource();
        using var release = new ManualResetEventSlim();
        var inCallback = Gate();
        using CancellationTokenRegistration registration = source.Token.Register(() =>
        {
            inCallback.SetResult();
            release.Wait(stop);
        });
        Task cancel = Task.Run(source.Cancel, stop);
        Task disposal;
        try
        {
            await inCallback.Task.WaitAsync(stop);
            disposal = registration.DisposeAsync().AsTask();
            Check(!disposal.IsCompleted, "Removal should wait for the in-flight callback.");
        }
        finally { release.Set(); }
        await Task.WhenAll(cancel, disposal);
        bool immediate = false;
        using CancellationTokenRegistration late = source.Token.Register(() => immediate = true);
        Check(immediate, "Registering against a canceled source should invoke synchronously.");

        int deadline = 100, clock = 0;
        int Spend(int ticks) { clock += ticks; return Math.Max(0, deadline - clock); }
        int queue = Spend(30), attempt = Spend(50), retryDelay = Spend(20);
        Check(queue == 70 && attempt == 20 && retryDelay == 0, "Deadline was reset in a lower layer.");
        Console.WriteLine("  disposal waited for callback; late registration ran synchronously; fake-clock budget 70 -> 20 -> 0");
    }

    private static Task Partitioning(CancellationToken stop)
    {
        int[] work = Enumerable.Range(0, 12).Select(i => i < 4 ? 9 : 1).ToArray();
        int[] staticLoad = [work[..4].Sum(), work[4..8].Sum(), work[8..].Sum()];
        int[] dynamicLoad = [0,0,0];
        foreach (int cost in work)
        {
            int worker = Array.IndexOf(dynamicLoad, dynamicLoad.Min());
            dynamicLoad[worker] += cost;
        }
        int[] ordered = Enumerable.Range(0, 12).AsParallel().AsOrdered().WithDegreeOfParallelism(3)
            .WithCancellation(stop).Select(i => work[i] * 2).ToArray();
        Check(ordered.SequenceEqual(work.Select(x => x * 2)) && staticLoad.Sum() == dynamicLoad.Sum(), "Coverage mismatch.");
        Console.WriteLine($"  fixed/dynamic simulated finish {staticLoad.Max()}/{dynamicLoad.Max()} ticks; ordered PLINQ kept all {ordered.Length} slots");
        return Task.CompletedTask;
    }

    private static Task Scan(CancellationToken stop)
    {
        int[] values = [2,5,1,4,3,6,1,2,4,7,1];
        const int width = 3;
        int blocks = (values.Length + width - 1) / width;
        int[] local = new int[values.Length], totals = new int[blocks];
        var options = new ParallelOptions { CancellationToken = stop };
        Parallel.For(0, blocks, options, block =>
        {
            for (int i = block * width; i < Math.Min((block + 1) * width, values.Length); i++)
                local[i] = totals[block] += values[i];
        });
        int[] tree = [.. totals];
        for (int distance = 1; distance < blocks; distance *= 2)
        {
            int step = distance;
            int[] prior = tree;
            tree = new int[blocks];
            Parallel.For(0, blocks, options, i => tree[i] = prior[i] + (i >= step ? prior[i - step] : 0));
        }
        int[] result = local.Select((x,i) => x + (i < width ? 0 : tree[i / width - 1])).ToArray();
        Check(result.SequenceEqual(values.Select((_, i) => values[..(i + 1)].Sum())), "Prefix coverage mismatch.");
        Console.WriteLine($"  {blocks} blocks, tree offsets agree with every sequential prefix, total {result[^1]}");
        return Task.CompletedTask;
    }

    private static Task Eviction(CancellationToken unused)
    {
        foreach (bool conditional in new[] { false, true })
        {
            var cache = new ConcurrentDictionary<string, object>();
            object failed = new(), replacement = new();
            cache["key"] = failed;
            object lateObservation = cache["key"];
            Check(cache.TryRemove(new KeyValuePair<string, object>("key", failed)), "Could not evict failed entry.");
            cache["key"] = replacement;
            bool removed = conditional ? cache.TryRemove(new KeyValuePair<string, object>("key", lateObservation)) : cache.TryRemove("key", out _);
            Check(removed != conditional && cache.ContainsKey("key") == conditional, "Eviction identity control failed.");
            Console.WriteLine($"  conditional={conditional}, late eviction removed replacement={removed}");
        }
        return Task.CompletedTask;
    }
}
