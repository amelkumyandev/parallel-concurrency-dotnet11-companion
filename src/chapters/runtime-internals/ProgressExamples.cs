using System.Collections.Concurrent;

internal static class ProgressExamples
{
    public static async Task CompareLockOrdersAsync(TimeSpan watchdog)
    {
        using var deadline = new CancellationTokenSource(watchdog);
        using var rescue = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        using var left = new SemaphoreSlim(1, 1);
        using var right = new SemaphoreSlim(1, 1);
        var aRequested = Gate();
        var bRequested = Gate();
        var beginSecond = Gate();

        async Task<bool> TakeBothAsync(SemaphoreSlim first, SemaphoreSlim second,
            TaskCompletionSource requested, CancellationToken stop)
        {
            await first.WaitAsync(stop);
            try
            {
                await beginSecond.Task.WaitAsync(stop);
                Task secondWait = second.WaitAsync(stop);
                requested.SetResult();
                await secondWait;
                second.Release();
                return true;
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return false;
            }
            finally
            {
                first.Release();
            }
        }

        Task<bool> a = TakeBothAsync(left, right, aRequested, rescue.Token);
        Task<bool> b = TakeBothAsync(right, left, bRequested, deadline.Token);
        Check(left.CurrentCount == 0 && right.CurrentCount == 0, "Each participant must hold a first permit.");
        beginSecond.SetResult();
        await Task.WhenAll(aRequested.Task, bRequested.Task).WaitAsync(deadline.Token);
        Check(!a.IsCompleted && !b.IsCompleted, "Each participant must be waiting for the other permit.");
        Console.WriteLine("Opposite order: A owns left and waits for right; B owns right and waits for left.");
        rescue.Cancel();
        Check(!await a.WaitAsync(deadline.Token) && await b.WaitAsync(deadline.Token),
            "The rescue must release A's first permit and let B finish.");
        Check(left.CurrentCount == 1 && right.CurrentCount == 1, "Both permits must be returned.");
        Console.WriteLine("Cancellation rescued the fixture through A's finally; both permits returned.");

        var firstHeld = Gate();
        var finishFirst = Gate();
        Task orderedA = TakeInOrderAsync(firstHeld, finishFirst.Task);
        await firstHeld.Task.WaitAsync(deadline.Token);
        var orderedBEntered = Gate();
        Task orderedB = TakeInOrderAsync(orderedBEntered, Task.CompletedTask);
        Check(!orderedBEntered.Task.IsCompleted, "B must wait at the first permit while owning neither.");
        finishFirst.SetResult();
        await Task.WhenAll(orderedA, orderedB).WaitAsync(deadline.Token);
        Check(left.CurrentCount == 1 && right.CurrentCount == 1, "Ordered version leaked a permit.");
        Console.WriteLine("Common order: both finish without rescue or a leaked permit.");

        async Task TakeInOrderAsync(TaskCompletionSource entered, Task pause)
        {
            await left.WaitAsync(deadline.Token);
            try
            {
                entered.SetResult();
                await pause.WaitAsync(deadline.Token);
                await right.WaitAsync(deadline.Token);
                right.Release();
            }
            finally
            {
                left.Release();
            }
        }
    }

    public static async Task CompareAsyncDependenciesAsync(TimeSpan watchdog)
    {
        await CheckAsyncCycleAsync(watchdog);
        await CheckOneWayDependencyAsync(watchdog);
    }

    public static async Task CheckAsyncCycleAsync(TimeSpan watchdog, LabObservation? observation = null)
    {
        using var deadline = new CancellationTokenSource(observation?.ExperimentLimit ?? watchdog);
        using var rescue = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var aFinished = Gate();
        var bFinished = Gate();
        LabTrace.Log.DependsOn("A", "B terminal");
        Task a = FinishAfterAsync(bFinished.Task, aFinished, rescue.Token);
        LabTrace.Log.DependsOn("B", "A terminal");
        Task b = FinishAfterAsync(aFinished.Task, bFinished, deadline.Token);
        Check(!a.IsCompleted && !b.IsCompleted, "Each async operation depends on the other.");
        Check(await Task.Run(() => 42, deadline.Token) == 42 && !a.IsCompleted && !b.IsCompleted,
            "A running worker cannot remove these dependency edges.");
        Console.WriteLine("Async-only cycle: unrelated pool work finished, but both dependent operations stayed pending.");

        if (observation is not null)
        {
            observation.Arrived("A waits for B, B waits for A, and an unrelated pool probe completed");
            await observation.Released.WaitAsync(deadline.Token);
            Check(!a.IsCompleted && !b.IsCompleted, "The cycle must remain pending until rescue.");
        }

        rescue.Cancel();
        try
        {
            await a;
            throw new InvalidOperationException("Expected the rescue cancellation.");
        }
        catch (OperationCanceledException error) when (error.CancellationToken == rescue.Token)
        {
        }
        await b.WaitAsync(deadline.Token);
        Console.WriteLine("An explicit terminal signal broke the cycle.");
    }

    public static async Task CheckOneWayDependencyAsync(TimeSpan watchdog)
    {
        using var deadline = new CancellationTokenSource(watchdog);
        var inputReady = Gate();
        var produced = Gate();
        LabTrace.Log.DependsOn("producer", "independent input");
        Task producer = FinishAfterAsync(inputReady.Task, produced, deadline.Token);
        LabTrace.Log.DependsOn("consumer", "producer terminal");
        Task consumer = produced.Task;
        inputReady.SetResult();
        await Task.WhenAll(producer, consumer).WaitAsync(deadline.Token);
        LabTrace.Log.Step("async.all.completed");
        Console.WriteLine("One-way dependency: input, producer, and consumer all completed.");
    }

    private static async Task FinishAfterAsync(Task dependency, TaskCompletionSource done, CancellationToken stop)
    {
        try
        {
            await dependency.WaitAsync(stop);
        }
        finally
        {
            // This signal means terminal completion, including the rescue path.
            done.TrySetResult();
        }
    }

    public static void CheckContext(TimeSpan watchdog)
    {
        using var context = new OneThreadContext();
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            int owner = Environment.CurrentManagedThreadId;
            var external = Gate();
            Task<int> operation = ResumeAsync(external.Task);
            external.SetResult();
            Check(context.WaitForPost(watchdog) && !operation.IsCompleted,
                "The continuation must be queued while its owner has not pumped messages.");
            Console.WriteLine("Single-thread context: I/O finished, resumption queued, parent result still pending.");
            context.RunOne();
            Check(operation.IsCompletedSuccessfully && operation.Result == owner,
                "Pumping the context must resume on its owner thread.");
            Console.WriteLine("Dispatching the queued continuation completed the result on the owner thread.");
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        static async Task<int> ResumeAsync(Task input)
        {
            await input;
            return Environment.CurrentManagedThreadId;
        }
    }

    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed class OneThreadContext : SynchronizationContext, IDisposable
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = new();
        private readonly ManualResetEventSlim _posted = new();

        public override void Post(SendOrPostCallback callback, object? state)
        {
            _queue.Enqueue((callback, state));
            _posted.Set();
        }

        public bool WaitForPost(TimeSpan timeout) => _posted.Wait(timeout);

        public void RunOne()
        {
            if (!_queue.TryDequeue(out var entry))
                throw new InvalidOperationException("Expected a posted continuation.");
            entry.Callback(entry.State);
        }

        public void Dispose() => _posted.Dispose();
    }
}
