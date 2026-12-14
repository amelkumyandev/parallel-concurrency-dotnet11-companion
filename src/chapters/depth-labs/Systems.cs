using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Text;

internal static partial class Labs
{
    private static void LatencyAccounting()
    {
        // Fixed observation at t=20. Each tuple retains original offered time.
        (int Offered, int? Finished)[] calls = [(0, 4), (1, 10), (2, 12), (3, null), (4, null)];
        int[] elapsed = calls.Where(x => x.Finished.HasValue)
            .Select(x => x.Finished!.Value - x.Offered).Order().ToArray();
        int p95 = elapsed[(int)Math.Ceiling(elapsed.Length * 0.95) - 1];
        int met = elapsed.Count(x => x <= 8);
        Check(p95 == 10 && met == 1 && calls.Count(x => x.Finished is null) == 2,
            "Completion quantile or offered denominator mismatch.");
        Console.WriteLine("  Completion-only P95 10 ticks; 1/5 met deadline; 2 still pending.");
    }

    [EventSource(Name = "DefinitiveGuide-Admission")]
    private sealed class AdmissionSource : EventSource
    {
        public static readonly AdmissionSource Log = new();

        [Event(1)] public void Offered(int id) => WriteEvent(1, id);
        [Event(2)] public void Admitted(int id) => WriteEvent(2, id);
        [Event(3)] public void Completed(int id) => WriteEvent(3, id);
    }

    private sealed class AdmissionListener : EventListener
    {
        public ConcurrentQueue<(int Event, int Id)> Events { get; } = new();

        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (eventSource.Name == "DefinitiveGuide-Admission")
                EnableEvents(eventSource, EventLevel.Informational);
        }

        protected override void OnEventWritten(EventWrittenEventArgs eventData)
        {
            if (eventData.EventId is >= 1 and <= 3 && eventData.Payload?[0] is int id)
                Events.Enqueue((eventData.EventId, id));
        }
    }

    private static async Task ObserveWaitsAsync(CancellationToken token)
    {
        using var events = new AdmissionListener();
        using var slot = new SemaphoreSlim(1, 1);
        await slot.WaitAsync(token);
        async Task ProcessAsync()
        {
            AdmissionSource.Log.Offered(42);
            await slot.WaitAsync(token);
            try
            {
                AdmissionSource.Log.Admitted(42);
                AdmissionSource.Log.Completed(42);
            }
            finally
            {
                slot.Release();
            }
        }

        Task work = ProcessAsync();
        Check(!work.IsCompleted && events.Events.SequenceEqual(new[] { (1, 42) }), "Wrong wait boundary.");
        slot.Release();
        await work;
        Check(events.Events.SequenceEqual(new[] { (1, 42), (2, 42), (3, 42) }), "Missing correlated events.");
        Console.WriteLine("  EventSource emitted offered(42), admitted(42), completed(42).");
    }

    private static async Task InvestigateAsync(CancellationToken token)
    {
        async Task<bool> ReproduceAsync(bool cleanup)
        {
            using var gate = new SemaphoreSlim(1, 1);
            await gate.WaitAsync(token);
            try
            {
                throw new IOException("Injected sink failure");
            }
            catch (IOException)
            {
            }
            finally
            {
                if (cleanup)
                    gate.Release();
            }
            return await gate.WaitAsync(0, token);
        }
        Check(!await ReproduceAsync(cleanup: false) && await ReproduceAsync(cleanup: true),
            "Failure injection or correction did not reproduce.");
        Console.WriteLine("  Injected sink fault stranded one permit; finally repaired the same history.");
    }

    private static async Task AdmissionAsync(CancellationToken token)
    {
        var limits = new TenantLimits(global: 2, perTenant: 1);
        using var a = limits.TryEnter("A");
        using var b = limits.TryEnter("B");
        Check(a is not null && b is not null && limits.TryEnter("A") is null && limits.TryEnter("C") is null,
            "Tenant and global bounds must both hold.");
        var release = Gate();
        async Task CompleteAsync(IDisposable lease)
        {
            using (lease)
                await release.Task.WaitAsync(token);
        }
        Task finishing = CompleteAsync(a!);
        release.SetResult();
        await finishing;
        using var c = limits.TryEnter("C");
        Check(c is not null && limits.TryEnter("A") is null, "Returned unit should admit exactly one new tenant.");
        Console.WriteLine("  Hot tenant rejected at one unit; global limit held; release admitted C.");
    }

    private sealed class TenantLimits(int global, int perTenant)
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, int> _occupied = [];
        private int _total;

        public IDisposable? TryEnter(string tenant)
        {
            lock (_gate)
            {
                int count = _occupied.GetValueOrDefault(tenant);
                if (_total == global || count == perTenant)
                    return null;
                _occupied[tenant] = count + 1;
                _total++;
                return new Lease(this, tenant);
            }
        }

        private void Leave(string tenant)
        {
            lock (_gate)
            {
                if (_occupied[tenant] == 1)
                    _occupied.Remove(tenant);
                else
                    _occupied[tenant]--;
                _total--;
            }
        }

        private sealed class Lease(TenantLimits owner, string tenant) : IDisposable
        {
            private TenantLimits? _owner = owner;
            public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Leave(tenant);
        }
    }

    private static async Task ReplayAsync(CancellationToken token)
    {
        string directory = Directory.CreateTempSubdirectory("definitive-guide-replay-").FullName;
        string path = Path.Combine(directory, "destination.txt");
        try
        {
            string first = await LaunchChildAsync(path, "skip", token);
            string retry = await LaunchChildAsync(path, "reply", token);
            Check(first.Length == 0 && retry == "ACK event-17" &&
                File.ReadAllLines(path).SequenceEqual(new[] { "event-17,42" }),
                "Restarted receiver repeated the committed effect.");
            Console.WriteLine("  Fresh receiver retried event-17 after lost acknowledgment; one journal record.");
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(directory);
        }
    }

    private static async Task<string> LaunchChildAsync(string path, string reply, CancellationToken token)
    {
        string host = Environment.ProcessPath ?? throw new InvalidOperationException("Missing current executable.");
        var start = new ProcessStartInfo(host) { RedirectStandardOutput = true, UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(AssemblyPath);
        start.ArgumentList.Add("--journal-child");
        start.ArgumentList.Add(path);
        start.ArgumentList.Add(reply);
        using Process child = Process.Start(start) ?? throw new InvalidOperationException("Receiver failed to launch.");
        try
        {
            string result = await child.StandardOutput.ReadToEndAsync(token);
            await child.WaitForExitAsync(token);
            Check(child.ExitCode == 0, "Receiver failed.");
            return result.Trim();
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill();
                await child.WaitForExitAsync();
            }
        }
    }

    private static void HandleJournalDelivery(string path, bool reply)
    {
        // The fixture launches one receiver at a time. The single record is both
        // the domain effect and the deduplication identity for this experiment.
        const string record = "event-17,42";
        if (!File.Exists(path))
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            stream.Write(Encoding.UTF8.GetBytes(record + "\n"));
            stream.Flush(flushToDisk: true);
        }
        Check(File.ReadAllLines(path).SequenceEqual(new[] { record }), "Unknown journal state.");
        if (reply)
            Console.WriteLine("ACK event-17");
    }

    private static void ComparePolicies()
    {
        (int Tenant, int Sequence)[] arrivals = [(0, 0), (0, 1), (0, 2), (1, 3)];
        var global = arrivals.Take(2).Select(item => item.Sequence).ToArray();
        var reserved = arrivals.GroupBy(item => item.Tenant)
            .Select(group => group.First().Sequence).ToArray();
        Check(global.SequenceEqual(new[] { 0, 1 }) && reserved.SequenceEqual(new[] { 0, 3 }),
            "Policy comparison did not use the fixed workload.");
        Console.WriteLine("  Two units either way; global admits 0,1 and reserved admits 0,3.");
    }

    private static void UpgradeOracle()
    {
        int[] input = Enumerable.Range(-100, 201).ToArray();
        int[] baseline = input.Select(x => x * x + 1).ToArray();
        var candidate = new int[input.Length];
        Parallel.For(0, input.Length, i => candidate[i] = input[i] * input[i] + 1);
        Check(candidate.SequenceEqual(baseline), "Equivalent candidate must match all positions.");
        candidate[0] = candidate[1];
        Check(!candidate.SequenceEqual(baseline), "Negative control must detect the duplicated result.");
        Console.WriteLine("  Positional oracle accepts 201 matching results and rejects a planted duplicate.");
    }
}
