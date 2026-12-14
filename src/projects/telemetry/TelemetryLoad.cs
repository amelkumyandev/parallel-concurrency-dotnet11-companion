using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading.Channels;

internal static class TelemetryLoad
{
    private const int Capacity = 64;
    private const int PayloadBytes = 1024;
    private const int InjectedFailureId = 11;
    private static readonly TimeSpan SinkDelay = TimeSpan.FromMilliseconds(20);

    private enum Outcome : byte { Unoffered, Rejected, Pending, Stored, Failed }

    internal static async Task RunAsync()
    {
        Console.WriteLine($"{RuntimeInformation.OSDescription.Trim()} | {RuntimeInformation.ProcessArchitecture} | .NET {Environment.Version}");
        Console.WriteLine("profile,offered,accepted,rejected,stored,failed,peak_payload_bytes,p95_queue_ms,max_queue_ms,drain_ms,stored_per_second,within_fixture_goals");
        await RunProfileAsync(overload: false);
        await RunProfileAsync(overload: true);
    }

    // The sweep varies only the number of buffered samples. The sink can own one more.
    internal static async Task CompareCapacityAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        using var rows = new StreamWriter(new FileStream(Path.Combine(directory, "events.csv"),
            FileMode.CreateNew, FileAccess.Write));
        using var results = new StreamWriter(new FileStream(Path.Combine(directory, "summary.csv"),
            FileMode.CreateNew, FileAccess.Write));
        rows.WriteLine("round,capacity,id,offer_ticks,dequeue_ticks,finish_ticks,outcome");
        results.WriteLine("round,capacity,offered,accepted,rejected,stored,failed,on_time,late,peak_payload_bytes,p95_queue_ms,drain_ms,elapsed_ms,clock_hz");
        Console.WriteLine($"{RuntimeInformation.OSDescription.Trim()} | {RuntimeInformation.ProcessArchitecture} | .NET {Environment.Version}");
        int[] capacities = [64, 16, 128];
        for (int round = 0; round < 3; round++)
        {
            for (int offset = 0; offset < capacities.Length; offset++)
                await RunProfileAsync(true, capacities[(round + offset) % capacities.Length], round + 1, rows, results);
        }
    }

    private static async Task RunProfileAsync(bool overload, int capacity = Capacity, int round = 0,
        TextWriter? rows = null, TextWriter? results = null)
    {
        const int burstTurns = 80;
        const int perBurst = 8;
        const int recoveryTurns = 20;
        const int steadyTurns = 64;
        int offered = overload ? burstTurns * perBurst + recoveryTurns : steadyTurns;
        var outcomes = new Outcome[offered];
        var queueAges = new List<double>(offered);
        var timing = rows is null ? null : new (long Offer, long Dequeue, long Finish)[offered];
        var intake = Channel.CreateBounded<Sample>(new BoundedChannelOptions(capacity)
        {
            SingleWriter = true,
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        CancellationToken stop = timeout.Token;
        var ledgerGate = new Lock();
        var resumeSink = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int nextId = 0, admitted = 0, queued = 0, owned = 0, peakBytes = 0, dequeued = 0;
        long began = Stopwatch.GetTimestamp();

        void Offer()
        {
            int id = nextId++;
            lock (ledgerGate)
            {
                if (timing is not null) timing[id].Offer = Stopwatch.GetTimestamp() - began;
                if (queued == capacity)
                {
                    outcomes[id] = Outcome.Rejected;
                    return;
                }

                byte[] payload = new byte[PayloadBytes];
                BinaryPrimitives.WriteInt32LittleEndian(payload, id);
                var item = new Sample(id, payload, timing is null ? Stopwatch.GetTimestamp() : began + timing[id].Offer);
                if (!intake.Writer.TryWrite(item))
                    throw new InvalidOperationException("The queue ledger granted admission but the channel refused it.");

                outcomes[id] = Outcome.Pending;
                admitted++;
                queued++;
                owned++;
                peakBytes = Math.Max(peakBytes, owned * PayloadBytes);
            }
        }

        async Task ConsumeAsync()
        {
            while (await intake.Reader.WaitToReadAsync(stop))
            {
                Sample item;
                long removedAt;
                lock (ledgerGate)
                {
                    if (!intake.Reader.TryRead(out item))
                        throw new InvalidOperationException("The sole reader lost an available item.");
                    queued--;
                    removedAt = Stopwatch.GetTimestamp();
                    if (timing is not null) timing[item.Id].Dequeue = removedAt - began;
                }
                dequeued++;
                queueAges.Add(Stopwatch.GetElapsedTime(item.AcceptedAt, removedAt).TotalMilliseconds);
                await resumeSink.Task.WaitAsync(stop);
                await Task.Delay(SinkDelay, stop);
                if (BinaryPrimitives.ReadInt32LittleEndian(item.Payload) != item.Id)
                    throw new InvalidOperationException("Payload did not retain the offered identity.");

                lock (ledgerGate)
                {
                    if (outcomes[item.Id] != Outcome.Pending)
                        throw new InvalidOperationException("The sink settled an item twice.");
                    outcomes[item.Id] = item.Id == InjectedFailureId ? Outcome.Failed : Outcome.Stored;
                    if (timing is not null) timing[item.Id].Finish = Stopwatch.GetTimestamp() - began;
                    item = default;
                    owned--;
                }
            }
        }

        async Task OfferTurnsAsync(int turns, int width, int periodMilliseconds)
        {
            for (int turn = 0; turn < turns; turn++)
            {
                for (int batchIndex = 0; batchIndex < width; batchIndex++)
                    Offer();
                await Task.Delay(periodMilliseconds, stop);
            }
        }

        Task worker = ConsumeAsync();
        long closedAt;
        try
        {
            if (overload)
            {
                const int pausedTurns = 15;
                await OfferTurnsAsync(pausedTurns, perBurst, 20);
                resumeSink.SetResult();
                await OfferTurnsAsync(burstTurns - pausedTurns, perBurst, 20);
                await OfferTurnsAsync(recoveryTurns, 1, 40);
            }
            else
            {
                resumeSink.SetResult();
                await OfferTurnsAsync(steadyTurns, 1, 40);
            }
        }
        finally
        {
            lock (ledgerGate)
            {
                closedAt = Stopwatch.GetTimestamp();
                intake.Writer.Complete();
            }
            resumeSink.TrySetResult();
            await worker;
        }
        long finishedAt = Stopwatch.GetTimestamp();

        int rejected = outcomes.Count(outcome => outcome == Outcome.Rejected);
        int stored = outcomes.Count(outcome => outcome == Outcome.Stored);
        int failed = outcomes.Count(outcome => outcome == Outcome.Failed);
        if (nextId != offered || offered != rejected + admitted || admitted != stored + failed ||
            dequeued != admitted || queueAges.Count != admitted || owned != 0 || queued != 0 || failed != 1 ||
            peakBytes > (capacity + 1) * PayloadBytes || (overload && rejected == 0))
            throw new InvalidOperationException("The offer, terminal, or payload ledger did not balance.");

        queueAges.Sort();
        double p95 = queueAges[(int)Math.Ceiling(queueAges.Count * .95) - 1];
        double drain = Stopwatch.GetElapsedTime(closedAt, finishedAt).TotalMilliseconds;
        if (timing is not null)
        {
            int onTime = 0;
            for (int id = 0; id < offered; id++)
            {
                var t = timing[id];
                if (outcomes[id] != Outcome.Rejected &&
                    (t.Offer > t.Dequeue || t.Dequeue > t.Finish || t.Finish == 0))
                    throw new InvalidOperationException("Invalid event timestamps.");
                if (outcomes[id] == Outcome.Stored && t.Finish - t.Offer <= Stopwatch.Frequency)
                    onTime++;
                rows!.WriteLine(FormattableString.Invariant(
                    $"{round},{capacity},{id},{t.Offer},{t.Dequeue},{t.Finish},{outcomes[id]}"));
            }
            double elapsed = Stopwatch.GetElapsedTime(began, finishedAt).TotalMilliseconds;
            string row = FormattableString.Invariant(
                $"{round},{capacity},{offered},{admitted},{rejected},{stored},{failed},{onTime},{stored-onTime},{peakBytes},{p95:F3},{drain:F3},{elapsed:F3},{Stopwatch.Frequency}");
            results!.WriteLine(row);
            Console.WriteLine(row);
            return;
        }
        double storesPerSecond = stored / Stopwatch.GetElapsedTime(began, finishedAt).TotalSeconds;
        bool withinGoals = rejected == 0 && p95 <= 200 && drain <= 2000;
        string profile = overload ? "bursts-pause-recovery" : "steady";
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{profile},{offered},{admitted},{rejected},{stored},{failed},{peakBytes},{p95:F1},{queueAges[^1]:F1},{drain:F1},{storesPerSecond:F1},{withinGoals}"));
    }

    private readonly record struct Sample(int Id, byte[] Payload, long AcceptedAt);
}
