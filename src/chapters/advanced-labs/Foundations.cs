using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

internal static partial class Labs
{
    private static async Task AdmissionAsync(CancellationToken stop)
    {
        var stored = new Dictionary<int, int>();
        foreach (bool commitFirst in new[] { false, true })
        {
            stored.Clear();
            var permission = Gate();
            var submitted = Gate();
            var waitEnds = new CancellationTokenSource();
            using (waitEnds)
            {
                async Task SaveAsync()
                {
                    await permission.Task.WaitAsync(stop);
                    if (!commitFirst) waitEnds.Token.ThrowIfCancellationRequested();
                    stored.Add(10, 42);
                    submitted.SetResult();
                }
                Task work = SaveAsync();
                if (commitFirst)
                {
                    permission.SetResult();
                    await submitted.Task.WaitAsync(stop);
                }
                waitEnds.Cancel();
                permission.TrySetResult();
                try { await work; }
                catch (OperationCanceledException) when (!commitFirst) { }
                Check(stored.ContainsKey(10) == commitFirst, "Cancellation changed the commit boundary.");
                bool applied = stored.TryAdd(10, 42);
                Check(applied != commitFirst && stored.Count == 1, "Retry identity was lost.");
                Console.WriteLine($"  prior commit={commitFirst}, retry applied={applied}, committed IDs={stored.Count}");
            }
        }
    }

    private static Task Greedy(CancellationToken _)
    {
        // Each row describes a unit-duration vertex and its prerequisite vertices.
        int[][] tree = [[], [], [], [], [], [], [], [], [0,1], [2,3], [4,5], [6,7], [8,9], [10,11], [12,13]];
        var done = new HashSet<int>();
        int full = 0, partial = 0;
        while (done.Count < tree.Length)
        {
            int[] ready = Enumerable.Range(0, tree.Length).Where(i => !done.Contains(i) && tree[i].All(done.Contains)).Take(4).ToArray();
            Check(ready.Length > 0, "DAG has no ready vertex.");
            if (ready.Length == 4) full++; else partial++;
            done.UnionWith(ready);
        }
        Check(full == 3 && partial == 2, "Unexpected greedy schedule.");
        int independentPeriod = new[] { 2, 5, 3 }.Max();
        int sharedPeriod = Math.Max(2 + 5, 3);
        Console.WriteLine($"  W=15, S=4, full={full}, partial={partial}, T4={full + partial}; pipeline period {independentPeriod} -> {sharedPeriod}");
        return Task.CompletedTask;
    }

    private static Task Queueing(CancellationToken _)
    {
        // Stable M/G/1 queue. Common arrival stream isolates service variability.
        var arrival = new Random(410);
        var service = new Random(723);
        double now = 0, fixedFree = 0, expFree = 0, fixedWait = 0, expWait = 0;
        const int samples = 200_000;
        for (int i = 0; i < samples; i++)
        {
            now += -Math.Log(1 - arrival.NextDouble()) / .8;
            double a = Math.Max(0, fixedFree - now);
            double b = Math.Max(0, expFree - now);
            fixedFree = now + a + 1;
            expFree = now + b - Math.Log(1 - service.NextDouble());
            if (i >= 2_000) { fixedWait += a; expWait += b; }
        }
        fixedWait /= samples - 2_000;
        expWait /= samples - 2_000;
        Check(fixedWait is > 1.6 and < 2.4 && expWait is > 3.2 and < 4.8, "Simulation departed from the analytical neighborhood.");
        Console.WriteLine($"  analytical means 2 and 4, simulated {fixedWait:F3} and {expWait:F3} time units");
        return Task.CompletedTask;
    }

    private static async Task WakeAsync(CancellationToken stop)
    {
        using var signal = new ManualResetEventSlim();
        var armed = Gate();
        long resumed = 0;
        string? schedulerTotals = null;
        Task worker = Task.Factory.StartNew(() =>
        {
            armed.SetResult();
            signal.Wait(stop);
            resumed = Stopwatch.GetTimestamp();
            if (OperatingSystem.IsLinux() && File.Exists("/proc/thread-self/schedstat"))
                schedulerTotals = File.ReadAllText("/proc/thread-self/schedstat").Trim();
        }, stop, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await armed.Task.WaitAsync(stop);
        long sent = Stopwatch.GetTimestamp();
        signal.Set();
        await worker;
        Check(resumed >= sent, "Wait returned before the signal.");
        Console.WriteLine($"  signal -> managed resumption {Stopwatch.GetElapsedTime(sent, resumed).TotalMilliseconds:F3} ms");
        if (schedulerTotals is not null) Console.WriteLine($"  Linux thread schedstat (cumulative): {schedulerTotals}");
    }

    private static unsafe Task CacheLines(CancellationToken stop)
    {
        const int iterations = 250_000;
        long[] counters = GC.AllocateArray<long>(32, pinned: true);
        int aligned;
        fixed (long* address = counters)
            aligned = (int)((64 - ((nuint)address & 63)) & 63) / sizeof(long);
        double separate = TimePair(8);
        double shared = TimePair(1);
        Console.WriteLine($"  64-byte model, same-line {shared:F2} ms, separate {separate:F2} ms; both counted {iterations * 2}");
        return Task.CompletedTask;

        double TimePair(int gap)
        {
            Array.Clear(counters);
            using var ready = new Barrier(3);
            Task Start(int slot) => Task.Factory.StartNew(() =>
            {
                ready.SignalAndWait(stop);
                for (int i = 0; i < iterations; i++) Interlocked.Increment(ref counters[slot]);
            }, stop, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Task left = Start(aligned), right = Start(aligned + gap);
            long start = Stopwatch.GetTimestamp();
            ready.SignalAndWait(stop);
            Task.WhenAll(left, right).WaitAsync(stop).GetAwaiter().GetResult();
            Check(counters[aligned] == iterations && counters[aligned + gap] == iterations, "Counter total differs.");
            return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
    }

    private sealed class Config { internal int Value; }

    private static async Task PublicationAsync(CancellationToken stop)
    {
        foreach (bool initializeFirst in new[] { false, true })
        {
            Config? current = null;
            var published = Gate();
            var observed = Gate();
            async Task PublishAsync()
            {
                var next = new Config();
                if (initializeFirst) next.Value = 42;
                Volatile.Write(ref current, next);
                published.SetResult();
                await observed.Task.WaitAsync(stop);
                if (!initializeFirst) next.Value = 42;
            }
            Task writer = PublishAsync();
            await published.Task.WaitAsync(stop);
            int actual = Volatile.Read(ref current)!.Value;
            observed.SetResult();
            await writer;
            Check(actual == (initializeFirst ? 42 : 0), "Publication result did not match the ordered schedule.");
            Console.WriteLine($"  initialization before release={initializeFirst}, acquiring reader observed={actual}");
        }
    }

    private sealed class Holder(int value) { internal int Value = value; }

    private static async Task ContextAsync(CancellationToken stop)
    {
        var changes = new ConcurrentQueue<bool>();
        var ambient = new AsyncLocal<Holder?>(change => changes.Enqueue(change.ThreadContextChanged));
        var root = new Holder(1);
        ambient.Value = root;
        var replaced = Gate();
        var read = Gate();
        Task<int> replacement = Task.Run(async () =>
        {
            ambient.Value = new Holder(90);
            replaced.SetResult();
            await read.Task.WaitAsync(stop);
            return ambient.Value!.Value;
        }, stop);
        await replaced.Task.WaitAsync(stop);
        int before = ambient.Value!.Value;
        await Task.Run(() => Interlocked.Exchange(ref ambient.Value!.Value, 2), stop);
        read.SetResult();
        int child = await replacement;
        int after = ambient.Value.Value;
        Check(before == 1 && after == 2 && child == 90 && changes.Contains(true), "Context trace lost isolation or aliasing.");
        Console.WriteLine($"  parent before={before}, shared mutation={after}, replacement child={child}, context notifications={changes.Count(x => x)}");
    }

    private static async Task PoolAsync(CancellationToken stop)
    {
        foreach (string profile in new[] { "cpu", "task", "event" })
        {
            var (status, output) = await ReadChildAsync(Child(true, "--pool", profile), stop);
            Check(status == 0, $"Pool child failed for {profile}.");
            Console.Write(output);
        }
    }

    private static void PoolChild(string profile)
    {
        ThreadPool.GetMinThreads(out _, out int completionMin);
        Check(ThreadPool.SetMinThreads(2, completionMin), "Could not configure the worker minimum.");
        using var events = new PoolEvents();
        using var release = new ManualResetEventSlim();
        var promise = Gate();
        var first = new ManualResetEventSlim();
        using (first)
        {
            using Process self = Process.GetCurrentProcess();
            long start = Stopwatch.GetTimestamp();
            TimeSpan cpuStart = self.TotalProcessorTime;
            var ages = new ConcurrentQueue<double>();
            var samples = new List<string>();
            var controller = new Thread(() =>
            {
                first.Wait(TimeSpan.FromSeconds(3));
                try
                {
                    for (int tick = 0; tick < 5; tick++)
                    {
                        Thread.Sleep(70);
                        samples.Add($"{ThreadPool.ThreadCount}/{ThreadPool.PendingWorkItemCount}");
                    }
                }
                finally { promise.TrySetResult(); release.Set(); }
            }) { IsBackground = true };
            controller.Start();
            Task[] work = Enumerable.Range(0, 18).Select(_ => Task.Run(() =>
            {
                ages.Enqueue(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                first.Set();
                if (profile == "task") promise.Task.Wait();
                else if (profile == "event") release.Wait();
                else
                {
                    long until = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 45;
                    while (Stopwatch.GetTimestamp() < until) Thread.SpinWait(16);
                }
            })).ToArray();
            Task.WaitAll(work);
            controller.Join();
            Check(ages.Count == 18, "Offered work did not complete.");
            Console.WriteLine($"  {profile}: workers/pending {string.Join(" ", samples)}, ready max {ages.Max():F1} ms, CPU {(self.TotalProcessorTime - cpuStart).TotalMilliseconds:F0} ms, reasons {string.Join(",", events.Reasons.Distinct().Order())}");
        }
    }

    private sealed class PoolEvents : EventListener
    {
        internal readonly ConcurrentQueue<string> Reasons = new();
        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "Microsoft-Windows-DotNETRuntime")
                EnableEvents(source, EventLevel.Informational, (EventKeywords)0x10000);
        }
        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (e.EventId == 55 && e.Payload is { Count: > 2 })
                Reasons?.Enqueue(Convert.ToString(e.Payload[2], CultureInfo.InvariantCulture) ?? "?");
        }
    }

    private static async Task SocketAsync(CancellationToken stop)
    {
        using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        using var client = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen();
        ValueTask connecting = client.ConnectAsync(listener.LocalEndPoint!, stop);
        using Socket server = await listener.AcceptAsync(stop);
        await connecting;
        byte[] storage = new byte[1];
        Task<int> io = server.ReceiveAsync(storage.AsMemory(), SocketFlags.None, stop).AsTask();
        Check(!io.IsCompleted, "The gated receive was not pending.");
        using var wait = new CancellationTokenSource();
        Task<int> observer = io.WaitAsync(wait.Token);
        wait.Cancel();
        try { await observer; throw new InvalidOperationException("Wait did not cancel."); }
        catch (OperationCanceledException) when (wait.IsCancellationRequested) { }
        Check(!io.IsCompleted, "The receive still owns the buffer.");
        Check(await client.SendAsync(new byte[] { 42 }.AsMemory(), SocketFlags.None, stop) == 1, "Short send.");
        Check(await io == 1 && storage[0] == 42, "The underlying receive did not complete.");
        client.Shutdown(SocketShutdown.Send);
        Check(await server.ReceiveAsync(storage.AsMemory(), SocketFlags.None, stop) == 0, "Missing EOF.");
        Console.WriteLine("  pending receive -> observer canceled -> I/O still pending -> byte 42 -> EOF");
    }
}
