using System.Diagnostics;

internal sealed class LabObservation : IDisposable
{
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan HoldTimeout = TimeSpan.FromMinutes(2);
    private readonly string _releasePath;
    private readonly CancellationTokenSource _stopWaiting = new();
    private readonly ManualResetEventSlim _ready = new();
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? _state;

    public LabObservation(string releasePath)
    {
        _releasePath = Path.GetFullPath(releasePath);
        if (File.Exists(_releasePath))
            throw new ArgumentException("Choose a release file that does not exist yet.", nameof(releasePath));
    }

    public TimeSpan ExperimentLimit => HoldTimeout + ReadyTimeout + ReadyTimeout;
    public CancellationToken StopWaiting => _stopWaiting.Token;
    public Task Released => _released.Task;

    public void Arrived(string state)
    {
        _state = state;
        _ready.Set();
    }

    // Top-level Main calls this on its own thread. The observer never occupies a pool worker.
    public void Record(string mode, Task experiment, bool beforeFix, bool probePool = false)
    {
        int probeCount = 0;
        using var probe = probePool
            ? new Timer(_ => Interlocked.Increment(ref probeCount), null, TimeSpan.Zero, TimeSpan.FromMilliseconds(250))
            : null;

        bool released;
        try
        {
            string state;
            if (beforeFix)
            {
                if (!_ready.Wait(ReadyTimeout))
                {
                    if (experiment.IsCompleted)
                        experiment.GetAwaiter().GetResult();
                    throw new TimeoutException("The lab did not reach the stalled state in time.");
                }
                state = _state!;
            }
            else
            {
                experiment.GetAwaiter().GetResult();
                state = "the operation completed and its result checks passed";
            }

            LabTrace.Log.Step(beforeFix ? "before-fix.ready" : "after-fix.ready");
            Console.WriteLine($"READY pid={Environment.ProcessId} mode={mode} {state}");
            var elapsed = Stopwatch.StartNew();
            while (!File.Exists(_releasePath) && elapsed.Elapsed < HoldTimeout)
                Thread.Sleep(100);
            released = File.Exists(_releasePath);
        }
        finally
        {
            LabTrace.Log.Step("observer.release");
            _stopWaiting.Cancel();
            _released.TrySetResult();
        }

        experiment.WaitAsync(ReadyTimeout).GetAwaiter().GetResult();
        LabTrace.Log.Step("scenario.checked");
        if (probePool)
            Console.WriteLine($"Unrelated ThreadPool probe callbacks completed: {Volatile.Read(ref probeCount)}");
        if (!released)
            throw new TimeoutException("The observation window expired before the release file appeared.");
    }

    public void Dispose()
    {
        _ready.Dispose();
        _stopWaiting.Dispose();
    }
}
