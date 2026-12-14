using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

internal static partial class Labs
{
    private static async Task ExecutionAsync(CancellationToken token)
    {
        var storage = Gate();
        var pending = new List<Receipt>();
        async Task PersistAsync(Receipt receipt)
        {
            await storage.Task.WaitAsync(token);
            receipt.Acknowledged = true;
        }

        var a = new Receipt(10);
        Task first = PersistAsync(a);
        pending.Add(a);
        pending.Add(new Receipt(11));
        Check(!first.IsCompleted && pending.All(x => !x.Acknowledged), "Admission is not a storage acknowledgment.");
        storage.SetResult();
        await first;
        Check(pending.Count == 2 && a.Acknowledged && !pending[1].Acknowledged, "Wrong receipt completed.");
        Console.WriteLine("  Accepted [10,11]; acknowledged [10].");
    }

    private sealed record Receipt(int Id)
    {
        public bool Acknowledged { get; set; }
    }

    private static void WorkSpan()
    {
        int[] costs = [3, 2, 4, 2, 1];
        int[][] parents = [[], [], [0], [1], [2, 3]];
        var finish = new int[costs.Length];
        for (int node = 0; node < costs.Length; node++)
            finish[node] = costs[node] + parents[node].Select(p => finish[p]).DefaultIfEmpty(0).Max();

        int work = costs.Sum();
        int span = finish.Max();
        int lowerBound = Math.Max((work + 1) / 2, span);
        Check(work == 12 && span == 8 && lowerBound == 8, "Wrong work/span result.");
        // Lanes [0,2,4] and [1,3] respect every dependency.
        Check(finish.SequenceEqual(new[] { 3, 2, 7, 4, 8 }), "Invalid earliest finishes.");
        Console.WriteLine("  Work 12; span 8; two-lane completion 8.");
    }

    private static void QueueArea()
    {
        (int at, int change)[] events = [(0, 1), (1, 1), (3, -1), (5, -1)];
        int previous = 0, inSystem = 0, area = 0;
        foreach (var (at, change) in events)
        {
            area += (at - previous) * inSystem;
            inSystem += change;
            previous = at;
        }

        int sojournTotal = (3 - 0) + (5 - 1);
        Check(area == sojournTotal && area == 7 && inSystem == 0, "Occupancy/residence mismatch.");
        Console.WriteLine("  Seven item-ticks over five ticks; both accounting methods agree.");
    }

    private static async Task ThreadStatesAsync(CancellationToken token)
    {
        using var release = new ManualResetEventSlim();
        var entered = Gate();
        var worker = new Thread(() =>
        {
            entered.SetResult();
            release.Wait();
        }) { IsBackground = true };
        worker.Start();
        try
        {
            await entered.Task.WaitAsync(token);
            Check(SpinWait.SpinUntil(() => (worker.ThreadState & ThreadState.WaitSleepJoin) != 0,
                TimeSpan.FromSeconds(5)), "The gated worker never entered a wait.");
            Check(!worker.Join(0), "A waiting worker is still alive.");
        }
        finally
        {
            release.Set();
            Check(worker.Join(TimeSpan.FromSeconds(5)), "The released worker did not terminate.");
        }
        Console.WriteLine("  Worker alive in WaitSleepJoin; then released and joined.");
    }

    private static void CacheGeometry()
    {
        int packedB = (int)Marshal.OffsetOf<PackedCounters>(nameof(PackedCounters.B));
        int separatedB = (int)Marshal.OffsetOf<SeparatedCounters>(nameof(SeparatedCounters.B));
        Check(packedB == 8 && separatedB == 64, "Unexpected field offsets.");
        Console.WriteLine("  Field offsets 8 and 64 bytes; no hardware timing inferred.");
    }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct PackedCounters
    {
        [FieldOffset(0)] public long A;
        [FieldOffset(8)] public long B;
    }

    [StructLayout(LayoutKind.Explicit, Size = 72)]
    private struct SeparatedCounters
    {
        [FieldOffset(0)] public long A;
        [FieldOffset(64)] public long B;
    }

    private static async Task PublicationAsync(CancellationToken token)
    {
        Configuration? slot = null;
        Task<int> reader = Task.Run(() =>
        {
            var spin = new SpinWait();
            Configuration? published;
            while ((published = Volatile.Read(ref slot)) is null)
            {
                token.ThrowIfCancellationRequested();
                spin.SpinOnce();
            }

            return published.Version + published.Limit;
        }, token);
        Volatile.Write(ref slot, new Configuration(7, 35));
        Check(await reader == 42, "Reader did not see coherent published fields.");
        Console.WriteLine("  Acquire observed configuration version 7 with limit 35.");
    }

    private sealed record Configuration(int Version, int Limit);

    private static async Task AmbientAsync(CancellationToken token)
    {
        var context = new AsyncLocal<string?> { Value = "caller" };
        var release = Gate();
        Task<string?> inherited = Task.Run<string?>(async () =>
        {
            await release.Task.WaitAsync(token).ConfigureAwait(false);
            return context.Value;
        }, token);
        Task<string?> detached;
        using (ExecutionContext.SuppressFlow())
            detached = Task.Run<string?>(() => context.Value, token);

        context.Value = "changed";
        release.SetResult();
        Check(await inherited == "caller" && await detached is null && context.Value == "changed",
            "Unexpected execution-context capture.");
        Console.WriteLine("  Captured caller context, suppressed context, and later caller change verified.");
    }

    private static async Task SocketAsync(CancellationToken token)
    {
        using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen(1);
        using var sender = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        await sender.ConnectAsync(listener.LocalEndPoint!, token);
        using var receiver = await listener.AcceptAsync(token);

        var buffer = new byte[2];
        ValueTask<int> pendingRead = receiver.ReceiveAsync(buffer.AsMemory(0, 1), token);
        Check(!pendingRead.IsCompleted, "No byte was sent yet.");
        Check(await sender.SendAsync(new byte[] { 17 }, token) == 1, "First send incomplete.");
        Check(await pendingRead == 1, "First read incomplete.");
        Check(await sender.SendAsync(new byte[] { 25 }, token) == 1, "Second send incomplete.");
        Check(await receiver.ReceiveAsync(buffer.AsMemory(1), token) == 1 &&
            buffer[0] + buffer[1] == 42, "Payload reconstruction failed.");
        sender.Shutdown(SocketShutdown.Send);
        Check(await receiver.ReceiveAsync(buffer.AsMemory(), token) == 0, "Expected orderly EOF.");
        Console.WriteLine("  Pending receive, two bytes in order, and orderly EOF.");
    }
}
