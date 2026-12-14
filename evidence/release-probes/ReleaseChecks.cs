using System.IO.Pipelines;
using System.Text.Json;
using System.Threading.Channels;
using System.Threading.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

internal static partial class ReleaseChecks
{
    internal static async Task VerifyStableChangesAsync(CancellationToken stop)
    {
        VerifyCSharp14();
        await VerifyEnumerableJoinAsync(stop);
        await VerifyRendezvousCancellationAsync(stop);
        await VerifyAsyncLinqAsync(stop);
        await VerifyPipeJsonAsync(stop);
        await VerifyHostStartupAsync(stop);
        await VerifyLimiterAsync(stop);
    }

    private static async Task VerifyEnumerableJoinAsync(CancellationToken stop)
    {
        var first = Gate();
        var second = Gate();
        int enumerated = 0;
        IEnumerable<Task> Deferred()
        {
            enumerated++;
            yield return first.Task;
            enumerated++;
            yield return second.Task;
        }
        Task join = Task.WhenAll(Deferred());
        Check(enumerated == 2 && !join.IsCompleted, "WhenAll must capture both inputs before returning its promise.");
        first.SetResult();
        Check(!join.IsCompleted, "The first completion must not complete the join.");
        second.SetResult();
        await join.WaitAsync(stop);
        Console.WriteLine(".NET 10 WhenAll: deferred inputs captured eagerly; both completions required.");
    }

    private static void VerifyCSharp14()
    {
        var counter = new AtomicTally();
        Parallel.For(0, 200, _ => { counter += 1; });
        Check(counter.Count == 200, "User-defined mutation must apply each addition to its stable receiver.");
        int evaluations = 0;
        int Compute() => ++evaluations;
        var configuration = new JobSettings();
        JobSettings? absent = null;
        absent?.BatchSize = Compute();
        configuration?.BatchSize = Compute();
        Check(evaluations == 1 && configuration!.BatchSize == 1, "Null-conditional assignment evaluated the wrong RHS.");
        var notifications = new AdmissionSignal(counter);
        int observed = 0;
        notifications.Accepted += value => observed = value;
        notifications.Publish();
        ReadValue increment = (in value) => value + 1;
        Check(increment(observed) == 201 && nameof(Channel<>) == "Channel",
            "Partial members, lambda parameter or unbound nameof changed.");
        Console.WriteLine("C# 14: validated field, conditional assignment, atomic +=, and partial members.");
    }

    private static async Task VerifyRendezvousCancellationAsync(CancellationToken stop)
    {
        var channel = Channel.CreateBounded<int>(0);
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(stop);
        Task skipped = channel.Writer.WriteAsync(11, cancelled.Token).AsTask();
        Task eligible = channel.Writer.WriteAsync(42, stop).AsTask();
        Check(!skipped.IsCompleted && !eligible.IsCompleted, "Rendezvous must wait for a match.");
        cancelled.Cancel();
        try
        {
            await skipped.WaitAsync(stop);
            throw new InvalidOperationException("The first writer must be cancelled.");
        }
        catch (OperationCanceledException error) when (error.CancellationToken == cancelled.Token)
        {
        }

        Check(await channel.Reader.ReadAsync(stop) == 42, "A cancelled rendezvous payload was delivered.");
        await eligible.WaitAsync(stop);
        channel.Writer.Complete();
        await channel.Reader.Completion.WaitAsync(stop);
        Console.WriteLine(".NET 10 rendezvous: cancelled unmatched write skipped; later payload transferred.");
    }

    private static async Task VerifyAsyncLinqAsync(CancellationToken stop)
    {
        int upstreamMoves = 0;
        async IAsyncEnumerable<int> Source()
        {
            for (int value = 1; value <= 3; value++)
            {
                await Task.Yield();
                upstreamMoves++;
                yield return value * 10;
            }
        }
        var entered = Gate();
        var resume = Gate();
        var query = Source().Select(async (value, token) =>
        {
            if (value == 10)
            {
                entered.SetResult();
                await resume.Task.WaitAsync(token);
            }
            return value + 1;
        });
        Task<int[]> pending = query.ToArrayAsync(stop).AsTask();
        try
        {
            await entered.Task.WaitAsync(stop);
            Check(upstreamMoves == 1 && !pending.IsCompleted, "Select worked ahead while its first projection was pending.");
        }
        finally
        {
            resume.TrySetResult();
        }
        int[] actual = await pending.WaitAsync(stop);
        Check(actual.SequenceEqual(new[] { 11, 21, 31 }), $"Async LINQ result changed: [{string.Join(", ", actual)}].");
        Console.WriteLine(".NET 10 AsyncEnumerable: pull stayed serial through the gated projection.");
    }

    private static async Task VerifyPipeJsonAsync(CancellationToken stop)
    {
        var pipe = new Pipe();
        bool writerCompleted = false;
        try
        {
            var read = JsonSerializer.DeserializeAsync<Sample>(pipe.Reader, JsonSerializerOptions.Strict, stop);
            await pipe.Writer.WriteAsync("{\"Id\":7,\"Value\":"u8.ToArray(), stop);
            Check(!read.IsCompleted, "A partial JSON document must not produce a sample.");
            await pipe.Writer.WriteAsync("42}"u8.ToArray(), stop);
            await pipe.Writer.CompleteAsync();
            writerCompleted = true;
            Check(await read == new Sample(7, 42), "Strict pipe deserialization changed the sample.");
        }
        finally
        {
            if (!writerCompleted)
                await pipe.Writer.CompleteAsync();
            await pipe.Reader.CompleteAsync();
        }
        try
        {
            JsonSerializer.Deserialize<Sample>("""{"Id":7,"Id":8,"Value":42}""", JsonSerializerOptions.Strict);
            throw new InvalidOperationException("Strict options accepted a duplicate ID.");
        }
        catch (JsonException)
        {
        }
        Console.WriteLine(".NET 10 PipeReader JSON: split sample decoded; duplicate identity rejected.");
    }

    private static async Task VerifyHostStartupAsync(CancellationToken stop)
    {
        using var prologue = new ManualResetEventSlim(false);
        var entered = Gate();
        var worker = new StartupWorker(prologue, entered);
        HostApplicationBuilder builder = Host.CreateApplicationBuilder([]);
        builder.Logging.ClearProviders();
        builder.Services.AddHostedService(_ => worker);
        using IHost host = builder.Build();
        try
        {
            await host.StartAsync(stop);
            await entered.Task.WaitAsync(stop);
            Check(worker.ExecuteTask is { IsCompleted: false }, "Host startup should not wait for the worker prologue.");
        }
        finally
        {
            prologue.Set();
        }
        await host.StopAsync(stop);
        Console.WriteLine(".NET 10 host startup: StartAsync completed while the worker prologue was gated.");
    }

    private static async Task VerifyLimiterAsync(CancellationToken stop)
    {
        using var limiter = new ConcurrencyLimiter(new ConcurrencyLimiterOptions
        {
            PermitLimit = 1,
            QueueLimit = 1,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst
        });
        var first = await limiter.AcquireAsync(cancellationToken: stop);
        Task<RateLimitLease> pending = limiter.AcquireAsync(cancellationToken: stop).AsTask();
        try
        {
            Check(first.IsAcquired && !pending.IsCompleted, "Permit or queue limit changed.");
            using RateLimitLease rejected = await limiter.AcquireAsync(cancellationToken: stop);
            Check(!rejected.IsAcquired, "Full waiting queue must reject the next acquisition.");
        }
        finally
        {
            first.Dispose();
        }
        using RateLimitLease granted = await pending.WaitAsync(stop);
        Check(granted.IsAcquired, "Returning the permit did not release the queued acquisition.");
        Console.WriteLine("Rate limiter migration target: one acquired, one queued, next rejected; queued lease granted.");
    }

    internal static async Task VerifyAsyncOutcomesAsync(CancellationToken stop)
    {
        Task<int> fast = AwaitThenAddAsync(Task.FromResult(41));
        Check(fast.IsCompletedSuccessfully && fast.Result == 42, "Completed operand took the wrong path.");
        var fault = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int> parent = AwaitThenAddAsync(fault.Task);
        Check(!parent.IsCompleted, "Incomplete operand should suspend.");
        fault.SetException(new GatedFailure());
        try
        {
            await parent.WaitAsync(stop);
            throw new InvalidOperationException("The parent should observe the fault.");
        }
        catch (GatedFailure)
        {
        }
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var blocked = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int> cancelledParent = AwaitThenAddAsync(blocked.Task);
        cancelled.Cancel();
        blocked.SetCanceled(cancelled.Token);
        try
        {
            await cancelledParent.WaitAsync(stop);
            throw new InvalidOperationException("The parent should acknowledge the same cancellation.");
        }
        catch (OperationCanceledException error) when (error.CancellationToken == cancelled.Token)
        {
        }
        Check(parent.IsFaulted && cancelledParent.IsCanceled, "The parent tasks must represent distinct terminal states.");
        Console.WriteLine("Async lowering: synchronous result, suspended fault, and cancellation identity matched.");
    }

    private static async Task<int> AwaitThenAddAsync(Task<int> work) => 1 + await work.ConfigureAwait(false);

    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed record Sample(int Id, int Value);
    private sealed class GatedFailure : Exception;

    private sealed class StartupWorker(ManualResetEventSlim prologue, TaskCompletionSource entered) : BackgroundService
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken)
        {
            entered.TrySetResult();
            prologue.Wait(stoppingToken);
            return Task.CompletedTask;
        }
    }
}

internal sealed class AtomicTally
{
    private int _total;
    public int Count => Volatile.Read(ref _total);
    public void operator +=(int delta) => Interlocked.Add(ref _total, delta);
}

internal delegate int ReadValue(in int value);

internal sealed class JobSettings
{
    public int BatchSize
    {
        get;
        set => field = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }
}

internal sealed partial class AdmissionSignal
{
    public partial AdmissionSignal(AtomicTally tally);
    public partial event Action<int>? Accepted;
}

internal sealed partial class AdmissionSignal
{
    private readonly Lock _gate = new();
    private readonly AtomicTally _tally;
    private Action<int>? _accepted;

    public partial AdmissionSignal(AtomicTally tally) => _tally = tally;

    public partial event Action<int>? Accepted
    {
        add { lock (_gate) _accepted += value; }
        remove { lock (_gate) _accepted -= value; }
    }

    public void Publish()
    {
        Action<int>? callbacks;
        lock (_gate)
            callbacks = _accepted;
        callbacks?.Invoke(_tally.Count);
    }
}
