internal static class ClrThreadLab
{
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(10);

    public static async Task RunAsync()
    {
        var promise = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var publisherReady = new ManualResetEventSlim(false);
        using var releasePublisher = new ManualResetEventSlim(false);
        Stamp publisherStamp = default;
        var publisher = new Thread(() =>
        {
            publisherStamp = ObserveThread();
            publisherReady.Set();
            if (releasePublisher.Wait(Watchdog))
                promise.SetResult(41);
            else
                promise.SetException(new TimeoutException("Publisher was not released."));
        }) { IsBackground = true, Name = "book-clr-publisher" };

        var ambient = new AsyncLocal<string?> { Value = "request-A" };
        var caller = ObserveThread();
        Console.WriteLine($"new Thread: alive={publisher.IsAlive}; state includes Unstarted=" +
                          publisher.ThreadState.HasFlag(ThreadState.Unstarted));
        publisher.Start();
        try
        {
            Require(publisherReady.Wait(Watchdog), "Publisher did not start.");
            Task<(int Result, Stamp Resume, string? Ambient)> observer = ObservePromiseAsync();
            Require(!promise.Task.IsCompleted && !observer.IsCompleted, "The closed gate should force suspension.");
            Console.WriteLine($"publisher live: managed={publisherStamp.Id}; pool={publisherStamp.Pool}");
            Console.WriteLine($"await entered on managed={caller.Id}; pool={caller.Pool}");
            Console.WriteLine($"promise={promise.Task.Status}; observing method={observer.Status}; gate closed");

            ambient.Value = "caller-changed";
            var scheduled = Task.Run(() => (Thread: ObserveThread(), CurrentTask: Task.CurrentId));
            var executed = await scheduled.WaitAsync(Watchdog);
            Require(executed.Thread.Pool && executed.CurrentTask == scheduled.Id && !observer.IsCompleted,
                "Expected a pool delegate to finish while the promise observer was suspended.");
            Console.WriteLine($"independent Task.Run: task={scheduled.Id}; CurrentId matched=True; " +
                              $"managed={executed.Thread.Id}; pool=True; observer pending");

            releasePublisher.Set();
            var result = await observer.WaitAsync(Watchdog);
            Require(result.Result == 42 && result.Ambient == "request-A" && result.Resume.Pool,
                "Unexpected result, context, or continuation executor.");
            Console.WriteLine($"resumed after publication: managed={result.Resume.Id}; pool=True; " +
                              $"ambient={result.Ambient}; result={result.Result}");
        }
        finally
        {
            releasePublisher.Set();
            Require(publisher.Join(Watchdog), "Publisher thread did not exit.");
        }

        Console.WriteLine($"after Join: publisher alive={publisher.IsAlive}; promise={promise.Task.Status}");

        async Task<(int, Stamp, string?)> ObservePromiseAsync()
        {
            int value = await promise.Task.ConfigureAwait(false);
            return (value + 1, ObserveThread(), ambient.Value);
        }
    }

    private static Stamp ObserveThread() =>
        new(Environment.CurrentManagedThreadId, Thread.CurrentThread.IsThreadPoolThread);

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private readonly record struct Stamp(int Id, bool Pool);
}
