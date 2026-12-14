using System.Collections.Concurrent;
using System.Threading.Channels;

internal static class BoundaryLabs
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private static TaskCompletionSource<int> Gate() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    // Chapter 13. Queue B only after A's synchronous prefix has returned.
    internal static async Task SchedulerTurnsAsync()
    {
        var pair = new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default, 1);
        var lane = pair.ExclusiveScheduler;
        var factory = new TaskFactory(lane);
        var release = Gate();
        var events = new ConcurrentQueue<string>();
        int version = 0;
        Task<bool>? first = null;
        try
        {
            Task<Task<bool>> outer = factory.StartNew(async () =>
            {
                int seen = version;
                events.Enqueue($"A reads {seen}");
                await release.Task.WaitAsync(Limit);
                Check(TaskScheduler.Current == lane, "A resumed outside the exclusive scheduler.");
                events.Enqueue($"A sees {version}");
                if (version != seen) return false;
                version++;
                return true;
            });
            first = await outer.WaitAsync(Limit);
            Check(!first.IsCompleted, "Expected a suspended inner task.");
            await factory.StartNew(() =>
            {
                version++;
                events.Enqueue($"B writes {version}");
            }).WaitAsync(Limit);
            release.SetResult(1);
            bool unchanged = await first.WaitAsync(Limit);
            Check(!unchanged && events.SequenceEqual(["A reads 0", "B writes 1", "A sees 1"]),
                "Missing intervening write.");
            Console.WriteLine(string.Join(" -> ", events));
            Console.WriteLine("outer complete, inner suspended at checkpoint; stale write rejected");
        }
        finally
        {
            release.TrySetResult(1);
            try { if (first != null) await first.WaitAsync(Limit); }
            finally { pair.Complete(); await pair.Completion.WaitAsync(Limit); }
        }
    }

    // Chapter 14. A closed gate fixes the order without timing assumptions.
    internal static async Task AwaitPathsAsync()
    {
        foreach (bool ready in new[] { true, false })
        {
            var gate = Gate();
            if (ready) gate.SetResult(2);
            var steps = new List<string>();
            async Task<int> AddAsync()
            {
                int carry = 40;
                steps.Add("enter");
                int delta = await gate.Task.ConfigureAwait(false);
                steps.Add("after");
                return carry + delta;
            }
            Task<int> operation = AddAsync();
            bool done = operation.IsCompleted;
            steps.Add("caller");
            if (!ready) gate.SetResult(2);
            int result = await operation.WaitAsync(Limit);
            string order = string.Join(" ", steps);
            Check(result == 42 && done == ready &&
                order == (ready ? "enter after caller" : "enter caller after"), "Invalid await order.");
            Console.WriteLine($"ready={ready} | {order} | done on return={done} | result={result}");
        }
    }

    // Chapter 15. A caller may stop waiting before the owner receives a fault.
    internal static async Task ObserverAsync()
    {
        using var interest = new CancellationTokenSource();
        var source = Gate();
        Task<int> work = source.Task;
        Task<int> view = work.WaitAsync(interest.Token);
        interest.Cancel();
        try { await view.WaitAsync(Limit); throw new InvalidOperationException("Unexpected result."); }
        catch (OperationCanceledException e) when (e.CancellationToken == interest.Token) { }
        Check(view.IsCanceled && !work.IsCompleted, "Cancellation leaked to the producer.");
        Console.WriteLine("observer canceled | owner pending");
        var failure = new IOException("late write");
        source.SetException(failure);
        try { await work.WaitAsync(Limit); throw new InvalidOperationException("Expected a fault."); }
        catch (IOException e) when (ReferenceEquals(e, failure)) { }
        Check(work.IsFaulted && view.IsCanceled, "Terminal outcomes changed.");
        Console.WriteLine("observer still canceled | owner observed IOException");
    }

    // Chapter 18. No barrier inside the winning Lazy: that would demand two initializers.
    internal static async Task FactoriesAsync()
    {
        foreach (bool useLazy in new[] { false, true })
        {
            using var both = new Barrier(2);
            var raw = new ConcurrentDictionary<string, int>();
            var lazy = new ConcurrentDictionary<string, Lazy<int>>();
            int attempts = 0, loads = 0;
            int Load() => Interlocked.Increment(ref loads);
            void Meet()
            {
                Interlocked.Increment(ref attempts);
                if (!both.SignalAndWait(Limit)) throw new TimeoutException("Second factory never entered.");
            }
            int Get()
            {
                if (!useLazy) return raw.GetOrAdd("k", _ => { Meet(); return Load(); });
                return lazy.GetOrAdd("k", _ =>
                {
                    Meet();
                    return new Lazy<int>(Load, LazyThreadSafetyMode.ExecutionAndPublication);
                }).Value;
            }
            Task<int> Start() => Task.Factory.StartNew(Get, CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
            int[] result = await Task.WhenAll(Start(), Start()).WaitAsync(Limit + Limit);
            int keys = useLazy ? lazy.Count : raw.Count;
            Check(result[0] == result[1] && keys == 1 && attempts == 2 && loads == (useLazy ? 1 : 2),
                "Unexpected publication or initialization count.");
            Console.WriteLine($"lazy={useLazy} | factories={attempts} | loads={loads} | keys={keys} | equal=True");
        }
    }

    // Chapter 20. Replay one schedule. Do not rely on a race to reproduce it.
    private sealed record Head(string Name, int Revision);
    internal static void Aba()
    {
        var a = new Head("A", 0);
        var b = new Head("B", 1);
        var c = new Head("C", 3);
        foreach (bool reuse in new[] { true, false })
        {
            Head slot = a;
            Head observed = Volatile.Read(ref slot);
            Interlocked.Exchange(ref slot, b);
            Interlocked.Exchange(ref slot, reuse ? a : new Head("A", 2));
            Head prior = Interlocked.CompareExchange(ref slot, c, observed);
            bool committed = ReferenceEquals(prior, observed);
            Check(committed == reuse && (committed ? ReferenceEquals(slot, c) : slot.Revision == 2),
                "CAS history changed.");
            Console.WriteLine($"reused={reuse} | stale CAS={committed} | final={slot.Name}{slot.Revision}");
        }
    }

    // Chapter 34. Logical ticks separate service capacity from wall-clock jitter.
    internal static void ServiceBound()
    {
        const int offered = 8, deadline = 3;
        Console.WriteLine("slots sinks rejected on-time late last-tick");
        foreach (var (slots, sinks) in new[] { (2, 1), (4, 1), (8, 1), (8, 2) })
        {
            var q = Channel.CreateBounded<int>(slots);
            var rejected = new List<int>();
            for (int id = 1; id <= offered; ++id)
                if (!q.Writer.TryWrite(id)) rejected.Add(id);
            q.Writer.Complete();
            int tick = 0, onTime = 0, late = 0;
            var completed = new List<int>();
            while (q.Reader.TryPeek(out _))
            {
                ++tick;
                for (int s = 0; s < sinks && q.Reader.TryRead(out int id); ++s)
                {
                    completed.Add(id);
                    if (tick <= deadline) onTime++; else late++;
                }
            }
            int accepted = Math.Min(slots, offered);
            Check(completed.SequenceEqual(Enumerable.Range(1, accepted)) &&
                rejected.SequenceEqual(Enumerable.Range(accepted + 1, offered - accepted)) &&
                onTime == Math.Min(accepted, sinks * deadline) && onTime + late == accepted &&
                tick == (accepted + sinks - 1) / sinks, "The service bound or FIFO ledger failed.");
            Console.WriteLine($"{slots,5} {sinks,5} {rejected.Count,8} {onTime,7} {late,4} {tick,9}");
        }
    }

    // Chapter 23. Two resident values discriminate newest from oldest.
    internal static async Task TwoSlotsAsync()
    {
        // Both producers see space before either tries to write.
        var shared = Channel.CreateBounded<int>(1);
        bool a = await shared.Writer.WaitToWriteAsync();
        bool b = await shared.Writer.WaitToWriteAsync();
        bool first = shared.Writer.TryWrite(1);
        bool second = shared.Writer.TryWrite(2);
        Check(a && b && first && !second && shared.Reader.TryRead(out int id) && id == 1,
            "A readiness check cannot reserve a slot.");
        shared.Writer.Complete();
        await shared.Reader.Completion.WaitAsync(Limit);
        Console.WriteLine($"ready A/B={a}/{b} | committed A/B={first}/{second}");
        foreach (var (mode, expected, lost) in new (BoundedChannelFullMode, int[], int[])[]
        {
            (BoundedChannelFullMode.Wait, [1, 2], []),
            (BoundedChannelFullMode.DropNewest, [1, 3], [2]),
            (BoundedChannelFullMode.DropOldest, [2, 3], [1]),
            (BoundedChannelFullMode.DropWrite, [1, 2], [3])
        })
        {
            var drops = new List<int>();
            var q = Channel.CreateBounded<int>(new BoundedChannelOptions(2) { FullMode = mode }, drops.Add);
            Check(q.Writer.TryWrite(1) && q.Writer.TryWrite(2), "Initial admission failed.");
            bool reported = q.Writer.TryWrite(3);
            q.Writer.Complete();
            var read = new List<int>();
            while (q.Reader.TryRead(out int item)) read.Add(item);
            await q.Reader.Completion.WaitAsync(Limit);
            Check(reported == (mode != BoundedChannelFullMode.Wait) &&
                read.SequenceEqual(expected) && drops.SequenceEqual(lost), "Wrong retained or discarded ID.");
            Console.WriteLine($"{mode} | write={reported} | read={string.Join(",", read)} | drop=[{string.Join(",", drops)}]");
        }
    }
}
