using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

if (args is ["--capture-child"])
{
    Console.WriteLine("result=42");
    Console.Error.WriteLine("diagnostic=fixture");
    return 7;
}

Console.WriteLine(RuntimeInformation.FrameworkDescription);
using var testTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
CancellationToken deadline = testTimeout.Token;

var channel = Channel.CreateBounded<int>(0);
Require(!channel.Writer.TryWrite(42), "A rendezvous write without a reader must not buffer an item.");
ValueTask write = channel.Writer.WriteAsync(42, deadline);
Require(!write.IsCompleted, "Before a reader arrives the waiting write must still be pending.");
Require(await channel.Reader.ReadAsync(deadline) == 42, "The reader must receive the handoff.");
await write;
channel.Writer.Complete();
await channel.Reader.Completion.WaitAsync(deadline);
Console.WriteLine("Zero-capacity handoff and completion: passed");

Volatile.ReadBarrier();
Volatile.WriteBarrier();
Console.WriteLine("Volatile.ReadBarrier and WriteBarrier: available and invoked");

int[] batch = [2, 3, 5];
Require(batch.TrackingSum() == 10, "The array receiver must bind to the span extension.");
Console.WriteLine("C# 14 span conversion at extension call: passed");

var ambient = new AsyncLocal<int> { Value = 7 };
var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
Task<int> observing = AsyncChecks.ObserveAsync(gate.Task, ambient);
Require(!observing.IsCompleted, "The continuation must be pending at the gate.");
ambient.Value = 11;
gate.SetResult();
Require(await observing.WaitAsync(deadline) == 7, "The captured ambient value must flow after suspension.");
MethodInfo method = typeof(AsyncChecks).GetMethod(nameof(AsyncChecks.ObserveAsync))!;
bool stateMachine = method.IsDefined(typeof(AsyncStateMachineAttribute), inherit: false);
#if BOOK_PROBE_RUNTIME_ASYNC
Require(!stateMachine, "The opted-in method must omit the compiler state-machine attribute.");
#else
Require(stateMachine, "The default method must carry the compiler state-machine attribute.");
#endif
Console.WriteLine($"AsyncLocal flow: passed; AsyncStateMachineAttribute={stateMachine}");
await ReleaseChecks.VerifyStableChangesAsync(deadline);
await ReleaseChecks.VerifyAsyncOutcomesAsync(deadline);

#if NET11_0_OR_GREATER
WorkOutcome result = new Completed(3);
int count = result switch
{
    Completed done => done.Count,
    Rejected => 0,
};
List<int> counts = [with(capacity: 16), count];
Require(counts[0] == 3 && counts.Capacity == 16, "Union matching and collection arguments must work.");
Console.WriteLine("C# 15 exhaustive union and collection arguments: passed");
await ReleaseChecks.VerifyNet11ChangesAsync(deadline);
#endif

HostApplicationBuilder builder = Host.CreateApplicationBuilder([]);
builder.Logging.ClearProviders();
builder.Services.AddHostedService<FailingWorker>();
IHost host = builder.Build();
bool sawWorkerFailure = false;
try
{
    await host.RunAsync(deadline);
}
catch (Exception exception) when (exception is WorkerFailureException ||
    exception is AggregateException aggregate &&
    aggregate.Flatten().InnerExceptions.Any(error => error is WorkerFailureException))
{
    sawWorkerFailure = true;
}
#if NET11_0_OR_GREATER
Require(sawWorkerFailure, "RunAsync must propagate the worker failure under default StopHost.");
#else
Require(!sawWorkerFailure, "RunAsync on .NET 10 completes on default StopHost in this scenario.");
#endif
Require(!deadline.IsCancellationRequested, "The host probe must finish without the watchdog.");
Console.WriteLine($"Host RunAsync propagated StopHost worker failure: {sawWorkerFailure}");
return 0;

static void Require(bool condition, string detail)
{
    if (!condition)
        throw new InvalidOperationException(detail);
}

static class BufferChecks
{
    extension(ReadOnlySpan<int> values)
    {
        public int TrackingSum()
        {
            int total = 0;
            foreach (int value in values)
                total += value;
            return total;
        }
    }
}

static class AsyncChecks
{
    public static async Task<int> ObserveAsync(Task gate, AsyncLocal<int> ambient)
    {
        await gate.ConfigureAwait(false);
        return ambient.Value;
    }
}

#if NET11_0_OR_GREATER
union WorkOutcome(Completed, Rejected);
sealed record Completed(int Count);
sealed record Rejected;
#endif

sealed class WorkerFailureException : Exception;

sealed class FailingWorker(IHostApplicationLifetime lifetime) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        await started.Task.WaitAsync(stoppingToken);
        throw new WorkerFailureException();
    }
}
