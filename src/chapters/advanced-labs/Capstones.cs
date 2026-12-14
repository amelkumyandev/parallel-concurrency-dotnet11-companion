using System.Buffers;
using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

internal static partial class Labs
{
    private static async Task TelemetryAsync(CancellationToken stop)
    {
        var intake = Channel.CreateBounded<int>(1);
        await intake.Writer.WriteAsync(1, stop);
        Task contested = intake.Writer.WriteAsync(2, stop).AsTask();
        Check(!contested.IsCompleted, "Second offer should wait.");
        intake.Writer.Complete();
        try { await contested; throw new InvalidOperationException("Admission after close."); }
        catch (ChannelClosedException) { }
        int owned = 1024;
        int accepted = await intake.Reader.ReadAsync(stop);
        await intake.Reader.Completion.WaitAsync(stop);
        var terminal = Gate();
        async Task FailInFlightAsync()
        {
            try { await terminal.Task.WaitAsync(stop); throw new InvalidDataException("Simulated sink rejection."); }
            catch (InvalidDataException) { }
            finally { Interlocked.Add(ref owned, -1024); }
        }
        Task drain = FailInFlightAsync();
        Check(accepted == 1 && owned == 1024 && !drain.IsCompleted, "Closing intake lost the in-flight payload.");
        terminal.SetResult();
        await drain;
        Check(owned == 0, "Failure leaked payload bytes.");
        int[] channel = await HandoffAsync(useRing: false);
        int[] ring = await HandoffAsync(useRing: true);
        Check(ring.SequenceEqual(channel) && ring.Length == 64, "Matched handoffs diverged.");
        Console.WriteLine("  waiting admission rejected at close; sink fault released 1024 bytes; matched active channel/ring delivered 64 equal IDs");

        async Task<int[]> HandoffAsync(bool useRing)
        {
            var bounded = Channel.CreateBounded<int>(4);
            var spsc = new SpscRing(4, long.MaxValue - 2);
            using var offerDone = new SemaphoreSlim(0);
            using var roundDone = new SemaphoreSlim(0);
            var received = new List<int>();
            Task consumer = Task.Run(async () =>
            {
                for (int round = 0; round < 16; round++)
                {
                    await offerDone.WaitAsync(stop);
                    for (int n = 0; n < 4; n++)
                    {
                        int value;
                        Check(useRing ? spsc.TryRead(out value) : bounded.Reader.TryRead(out value), "Missing offered item.");
                        received.Add(value);
                    }
                    roundDone.Release();
                }
            }, stop);
            for (int round = 0; round < 16; round++)
            {
                for (int n = 0; n < 4; n++)
                    Check(useRing ? spsc.TryWrite(round * 4 + n) : bounded.Writer.TryWrite(round * 4 + n), "Matched capacity reached too early.");
                Check(!(useRing ? spsc.TryWrite(-1) : bounded.Writer.TryWrite(-1)), "Offer exceeded capacity.");
                offerDone.Release();
                await roundDone.WaitAsync(stop);
            }
            await consumer;
            return received.ToArray();
        }
    }

    private static async Task SupervisorsAsync(CancellationToken stop)
    {
        var capture = new Balances(10, 0);
        int oldDebit = capture.Debit;
        var updated = new Balances(0, 10);
        int mixed = oldDebit + updated.Credit;
        Check(mixed == 20 && capture.Debit + capture.Credit == 10 && updated.Debit + updated.Credit == 10, "Snapshot boundary not isolated.");
        using var permit = new SemaphoreSlim(1, 1);
        var release = Gate();
        var started = Gate();
        using var abandon = new CancellationTokenSource();
        async Task OwnAttemptAsync()
        {
            await permit.WaitAsync(stop);
            started.SetResult();
            try { await release.Task.WaitAsync(stop); } // External dependency ignores observer cancellation.
            finally { permit.Release(); }
        }
        Task owner = OwnAttemptAsync();
        await started.Task.WaitAsync(stop);
        Task observer = owner.WaitAsync(abandon.Token);
        abandon.Cancel();
        try { await observer; throw new InvalidOperationException("Observer should cancel."); }
        catch (OperationCanceledException) when (abandon.IsCancellationRequested) { }
        bool stayedHeld = permit.CurrentCount == 0;
        release.SetResult();
        await owner;
        Check(stayedHeld && permit.CurrentCount == 1, "The permit did not follow attempt lifetime.");
        Console.WriteLine("  two complete versions sum to 10, mixed read sums to 20; after observer left, attempt retained its permit until joined");
    }

    private sealed record Balances(int Debit, int Credit);

    private static async Task InferenceAsync(CancellationToken stop)
    {
        string model = Path.Combine(AppContext.BaseDirectory, "double.onnx");
        foreach (int intra in new[] { 1, 2 })
        {
            using var options = new SessionOptions { IntraOpNumThreads = intra, InterOpNumThreads = 1 };
            using var session = new InferenceSession(model, options);
            foreach (int workers in new[] { 1, 2 })
            {
                float[][] inputs = [[1, 2, 3], [4]];
                var clock = Stopwatch.StartNew();
                await Parallel.ForEachAsync(inputs, new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = stop },
                    (input, _) =>
                    {
                        Check(Infer(session, input).SequenceEqual(input.Select(x => 2 * x)), "CPU scorer and oracle disagree.");
                        return ValueTask.CompletedTask;
                    });
                Console.WriteLine($"  model 2*x, CPU app-workers={workers}, provider-intra={intra}, 4 values verified, elapsed={clock.Elapsed.TotalMilliseconds:F2} ms");
            }
        }

        var intake = Channel.CreateUnbounded<float>();
        Check(intake.Writer.TryWrite(2) && intake.Writer.TryWrite(3) && intake.Writer.TryWrite(4), "Batch input missing.");
        Check(await MakeBatchAsync(intake.Reader, stop) is ([2, 3, 4], false), "Expected a full batch.");
        Check(intake.Writer.TryWrite(6), "Age control missing.");
        Check(await MakeBatchAsync(intake.Reader, stop) is ([6], true), "Expected an age-limited partial batch.");
        intake.Writer.Complete();
        using var baselineOptions = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1 };
        using var baseline = new InferenceSession(model, baselineOptions);
        var pool = ArrayPool<float>.Shared;
        float[] buffer = pool.Rent(1);
        buffer[0] = 21;
        var submitted = Gate();
        var letProviderRead = Gate();
        int returned = 0;
        async Task<float> InvokeAsync()
        {
            submitted.SetResult();
            try
            {
                await letProviderRead.Task.WaitAsync(stop);
                return Infer(baseline, buffer.AsMemory(0, 1))[0];
            }
            finally { pool.Return(buffer); Interlocked.Increment(ref returned); }
        }
        Task<float> provider = InvokeAsync();
        await submitted.Task.WaitAsync(stop);
        using var deadline = new CancellationTokenSource();
        Task<float> observer = provider.WaitAsync(deadline.Token);
        deadline.Cancel();
        try { await observer; throw new InvalidOperationException("Observer should expire."); }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
        bool stillOwned = Volatile.Read(ref returned) == 0;
        letProviderRead.SetResult();
        Check(await provider == 42 && stillOwned && returned == 1, "Buffer ownership ended before the provider.");
        Console.WriteLine("  batches: full 3, timed 1; expired observer left storage owned until the CPU provider returned 42");
        await CheckBatchEndingsAsync(stop);
    }

    private static float[] Infer(InferenceSession session, Memory<float> input)
    {
        using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results =
            session.Run([NamedOnnxValue.CreateFromTensor("x", new DenseTensor<float>(input, [input.Length]))]);
        return results.Single().AsTensor<float>().ToArray();
    }

    private static Task Decision(CancellationToken _)
    {
        string[] burst = ["hot", "hot", "hot", "cold"];
        string[] hotOnly = ["hot", "hot", "hot", "hot"];
        string[] Admit(string[] offered, bool reserve)
        {
            string[] hot = offered.Where(x => x == "hot").Take(reserve ? 1 : 2).ToArray();
            return reserve ? [.. hot, .. offered.Where(x => x == "cold").Take(1)] : offered.Take(2).ToArray();
        }
        string[] shared = Admit(burst, false), reserved = Admit(burst, true);
        Check(!shared.Contains("cold") && reserved.Contains("cold") && Admit(hotOnly, false).Length == 2 &&
              Admit(hotOnly, true).Length == 1, "Decision trace did not reverse on the stated requirement.");
        Console.WriteLine("  cold guarantee chooses reserved admission; if hot-only goodput must be 2, shared chooses 2 over reserved 1");
        return Task.CompletedTask;
    }

    private static async Task UpgradeAsync(CancellationToken stop)
    {
        int[] input = Enumerable.Range(0, 257).ToArray();
        int[] reference = input.Select(i => checked(i * i)).ToArray();
        int[] candidate = new int[input.Length];
        await Parallel.ForEachAsync(input, stop, (i, _) =>
        {
            candidate[i] = checked(i * i);
            return ValueTask.CompletedTask;
        });
        Check(reference.SequenceEqual(candidate), "Differential contract failed.");
        (candidate[0], candidate[1]) = (candidate[1], candidate[0]);
        Check(reference.Sum() == candidate.Sum() && !reference.SequenceEqual(candidate), "Negative control was not detected.");
        Console.WriteLine("  identity oracle accepted 257 values and rejected a permutation that preserved the aggregate");
    }

    private static async Task DescendantAsync(CancellationToken stop)
    {
        string release = Path.Combine(Path.GetTempPath(), "book-descendant-" + Guid.NewGuid().ToString("N"));
        using Process root = Process.Start(Child(true, "--pipe-child", "root", release)) ??
            throw new InvalidOperationException("Could not start root process.");
        Task<string> stderr = root.StandardError.ReadToEndAsync(stop);
        Task<string> remaining = root.StandardOutput.ReadToEndAsync(stop);
        try
        {
            await root.WaitForExitAsync(stop);
            Check(root.ExitCode == 0 && !remaining.IsCompleted, "Root exit should leave a descendant writing handle open.");
            await File.WriteAllTextAsync(release, "finish", stop);
            Check((await remaining).Contains("descendant-finished", StringComparison.Ordinal) && (await stderr).Length == 0, "Expected EOF after descendant release.");
            Console.WriteLine("  root exited while stdout EOF was pending; descendant finished, then EOF");
        }
        finally
        {
            if (!File.Exists(release)) File.WriteAllText(release, "finish");
            try { await Task.WhenAll(remaining, stderr).WaitAsync(TimeSpan.FromSeconds(9)); }
            catch (Exception e) when (e is TimeoutException or OperationCanceledException) { }
            finally { File.Delete(release); }
        }
    }

    private static void PipeChild(string role, string release)
    {
        if (role == "root")
        {
            using Process child = Process.Start(Child(false, "--pipe-child", "descendant", release)) ??
                throw new InvalidOperationException("Could not create descendant.");
            Console.WriteLine($"root started descendant {child.Id}");
        }
        else
        {
            long start = Stopwatch.GetTimestamp();
            while (!File.Exists(release) && Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(8))
                Thread.Sleep(20);
            Console.WriteLine("descendant-finished");
        }
    }
}
