using System.Collections.Concurrent;

TimeSpan watchdog = TimeSpan.FromSeconds(10);

bool traceStart = args is [_, "--observe", _, "--trace-start"];
if (traceStart || args is [_, "--observe", _])
{
    string observedMode = args[0];
    using var observation = new LabObservation(args[2]);
    if (traceStart)
    {
        Console.WriteLine($"ATTACH pid={Environment.ProcessId} mode={observedMode}");
        LabTrace.Log.WaitForCollector(TimeSpan.FromSeconds(25));
    }
    LabTrace.Log.Step("scenario.begin");
    switch (observedMode)
    {
        case "pool-blocking":
            observation.Record(observedMode, CheckPoolAsync(true, watchdog, observation: observation), beforeFix: true);
            break;
        case "pool-await":
            observation.Record(observedMode, CheckPoolAsync(false, watchdog), beforeFix: false);
            break;
        case "scheduler-blocking":
            observation.Record(observedMode, CheckSerialWaitAsync(watchdog, true, observation), beforeFix: true, probePool: true);
            break;
        case "scheduler-await":
            observation.Record(observedMode, CheckSerialWaitAsync(watchdog, false), beforeFix: false, probePool: true);
            break;
        case "async-cycle":
            observation.Record(observedMode, ProgressExamples.CheckAsyncCycleAsync(watchdog, observation), beforeFix: true, probePool: true);
            break;
        case "async-one-way":
            observation.Record(observedMode, ProgressExamples.CheckOneWayDependencyAsync(watchdog), beforeFix: false, probePool: true);
            break;
        case "collection-blocking":
            observation.Record(observedMode, CheckCollectionCapacityAsync(watchdog, true, observation), beforeFix: true, probePool: true);
            break;
        case "collection-reordered":
            observation.Record(observedMode, CheckCollectionCapacityAsync(watchdog, false), beforeFix: false, probePool: true);
            break;
        default:
            Console.Error.WriteLine("Observation modes: pool-blocking, pool-await, scheduler-blocking, scheduler-await, async-cycle, async-one-way, collection-blocking, collection-reordered.");
            return 2;
    }
    return 0;
}

switch (args is [var mode] ? mode : "")
{
    case "pool-blocking":
        await CheckPoolAsync(blockWorker: true, watchdog);
        break;
    case "pool-await":
        await CheckPoolAsync(blockWorker: false, watchdog);
        break;
    case "pool-spare":
        await CheckPoolAsync(blockWorker: true, watchdog, workers: 2);
        break;
    case "deadlock":
        await ProgressExamples.CompareLockOrdersAsync(watchdog);
        break;
    case "async-cycle":
        await ProgressExamples.CompareAsyncDependenciesAsync(watchdog);
        break;
    case "context":
        ProgressExamples.CheckContext(watchdog);
        break;
    case "scheduler":
        await CheckSchedulerAsync(watchdog);
        break;
    case "scheduler-deadlock":
        await CheckSerialWaitAsync(watchdog);
        break;
    case "collection-deadlock":
        await CheckCollectionCapacityAsync(watchdog);
        break;
    case "parallel":
        await CheckParallelWorkersAsync(watchdog);
        break;
    default:
        Console.Error.WriteLine("Choose pool-blocking, pool-await, pool-spare, deadlock, async-cycle, context, scheduler, scheduler-deadlock, collection-deadlock, or parallel.");
        return 2;
}

return 0;

static async Task CheckPoolAsync(bool blockWorker, TimeSpan watchdog, int workers = 1, LabObservation? observation = null)
{
    ThreadPool.GetMinThreads(out _, out int minIo);
    ThreadPool.GetMaxThreads(out _, out int maxIo);
    Require(ThreadPool.SetMinThreads(workers, minIo), "Could not set the fixture's worker minimum.");
    Require(ThreadPool.SetMaxThreads(workers, maxIo), "Could not set the fixture's worker maximum.");

    var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    TimeSpan experimentLimit = observation?.ExperimentLimit ?? watchdog;
    Task<bool> handler = Task.Run(async () =>
    {
        // The queued callback owns the promise. The promise itself has no delegate.
        _ = Task.Run(() =>
        {
            LabTrace.Log.Step("pool.callback.executed");
            completion.SetResult();
        });
        if (blockWorker)
        {
            LabTrace.Log.Step("pool.handler.block");
            observation?.Arrived("handler reaches Task.Wait with its completion callback queued");
            return WaitForLabTask(completion.Task, workers == 1 ? TimeSpan.FromMilliseconds(300) : watchdog, observation);
        }

        LabTrace.Log.Step("pool.handler.await");
        await completion.Task.WaitAsync(watchdog);
        LabTrace.Log.Step("pool.handler.resumed");
        return true;
    });

    bool completedWithinWait = await handler.WaitAsync(experimentLimit);
    await completion.Task.WaitAsync(watchdog);
    Require(completedWithinWait == (!blockWorker || workers == 2), "Unexpected order at the configured worker limit.");
    Console.WriteLine(workers == 2
        ? "A second eligible worker ran the callback while the first worker waited."
        : blockWorker
            ? observation is null ? "Blocking wait timed out, then queued completion ran." : "Blocking wait ended, then queued completion ran."
            : "Await yielded the worker, and queued completion resumed the handler.");
}

static bool WaitForLabTask(Task dependency, TimeSpan quickTimeout, LabObservation? observation)
{
    if (observation is null)
        return dependency.Wait(quickTimeout);

    try
    {
        return dependency.Wait(observation.ExperimentLimit, observation.StopWaiting);
    }
    catch (OperationCanceledException) when (observation.StopWaiting.IsCancellationRequested)
    {
        // The observer cancels this wait only after the diagnostic tools finish.
        return false;
    }
}

static async Task CheckSchedulerAsync(TimeSpan watchdog)
{
    using var scheduler = new SerialScheduler();
    var factory = new TaskFactory(scheduler);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var ambient = new AsyncLocal<string?> { Value = "job-42" };

    try
    {
        Task<Task<int>> outer = factory.StartNew(async () =>
        {
            Require(TaskScheduler.Current == scheduler, "The delegate started under the wrong scheduler.");
            await release.Task;
            Require(TaskScheduler.Current == scheduler, "The captured scheduler did not handle the resumption.");
            return Environment.CurrentManagedThreadId;
        });

        Task<int> inner = await outer.WaitAsync(watchdog);
        Require(!inner.IsCompleted, "The inner operation finished before the gate opened.");
        Console.WriteLine("StartNew completed the outer task while the async operation remained pending.");

        Task<bool> hidden = factory.StartNew(
            () => TaskScheduler.Current == TaskScheduler.Default &&
                Environment.CurrentManagedThreadId == scheduler.WorkerId,
            CancellationToken.None, TaskCreationOptions.HideScheduler, scheduler);
        Require(await hidden.WaitAsync(watchdog), "HideScheduler changed placement or exposed the custom scheduler.");

        Task<Task<bool>> detached = factory.StartNew(async () =>
        {
            await release.Task.ConfigureAwait(false);
            return TaskScheduler.Current == TaskScheduler.Default && ambient.Value == "job-42";
        });
        Task<bool> detachedInner = await detached.WaitAsync(watchdog);
        Require(!detachedInner.IsCompleted, "The second operation finished before the gate opened.");
        release.SetResult();

        Require(await inner.WaitAsync(watchdog) == scheduler.WorkerId, "The continuation missed the serial worker.");
        Require(await detachedInner.WaitAsync(watchdog), "ConfigureAwait(false) changed ambient flow or captured the scheduler.");
        Console.WriteLine("Scheduler capture, HideScheduler, and ambient flow followed their separate policies.");

        Task<bool> longRunning = Task.Factory.StartNew(
            () => !Thread.CurrentThread.IsThreadPoolThread,
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Require(await longRunning.WaitAsync(watchdog), "The default scheduler did not use the expected dedicated path.");
        Console.WriteLine("Default LongRunning used a thread outside the pool.");
    }
    finally
    {
        release.TrySetResult();
    }
}

static async Task CheckSerialWaitAsync(TimeSpan watchdog, bool? blockParent = null, LabObservation? observation = null)
{
    using var scheduler = new SerialScheduler();
    var factory = new TaskFactory(scheduler);
    if (blockParent != false)
    {
        Task<Task<int>> blockedParent = factory.StartNew(() =>
        {
            Task<int> child = factory.StartNew(RunChild);
            LabTrace.Log.Step("scheduler.parent.block");
            observation?.Arrived("parent reaches Task.Wait with child queued to its own lane");
            Require(!WaitForLabTask(child, TimeSpan.FromMilliseconds(300), observation), "The child ran while the parent owned the only lane.");
            Require(!child.IsCompleted, "The child should still be queued at the end of the wait.");
            return child;
        });

        Task<int> queuedChild = await blockedParent.WaitAsync(observation?.ExperimentLimit ?? watchdog);
        Require(await queuedChild.WaitAsync(watchdog) == scheduler.WorkerId, "The child missed the freed lane.");
        Console.WriteLine(observation is null
            ? "The blocked parent timed out, returned the lane, and the queued child ran."
            : "The parent's blocking wait ended, it returned the lane, and the queued child ran.");
    }

    if (blockParent == true)
        return;

    Task<int> asyncParent = factory.StartNew(async () =>
    {
        Task<int> child = factory.StartNew(RunChild);
        Require(!child.IsCompleted, "The child ran before the parent suspended.");
        LabTrace.Log.Step("scheduler.parent.await");
        Require(await child == scheduler.WorkerId, "The child ran outside the serial lane.");
        Require(TaskScheduler.Current == scheduler, "The continuation did not return through the serial scheduler.");
        LabTrace.Log.Step("scheduler.parent.resumed");
        return Environment.CurrentManagedThreadId;
    }).Unwrap();

    Require(await asyncParent.WaitAsync(watchdog) == scheduler.WorkerId, "The parent did not resume on the lane.");
    Console.WriteLine("Await returned the lane, the child ran, and the parent resumed on the lane.");

    static int RunChild()
    {
        LabTrace.Log.Step("scheduler.child.executed");
        return Environment.CurrentManagedThreadId;
    }
}

static async Task CheckCollectionCapacityAsync(TimeSpan watchdog, bool? blockProducer = null, LabObservation? observation = null)
{
    using var items = new BlockingCollection<int>(boundedCapacity: 1);
    var gate = new object();
    if (blockProducer != false)
    {
        using var producerOwnsGate = new ManualResetEventSlim();
        using var consumerSawBusyGate = new ManualResetEventSlim();
        items.Add(1);

        Task<int> consumer = Task.Run(() =>
        {
            Require(producerOwnsGate.Wait(watchdog), "The producer never acquired the gate.");
            if (Monitor.TryEnter(gate))
            {
                Monitor.Exit(gate);
                throw new InvalidOperationException("The consumer acquired the gate while the producer should own it.");
            }
            consumerSawBusyGate.Set();
            LabTrace.Log.Step("collection.consumer.waits-gate");
            lock (gate)
            {
                Require(items.TryTake(out int item), "The initial item disappeared.");
                return item;
            }
        });

        Task blockedProducer = Task.Run(() =>
        {
            lock (gate)
            {
                LabTrace.Log.Step("collection.producer.holds-gate");
                producerOwnsGate.Set();
                Require(consumerSawBusyGate.Wait(watchdog), "The consumer did not reach the gate.");
                LabTrace.Log.Step("collection.producer.waits-slot");
                if (observation is null)
                {
                    Require(!items.TryAdd(2, TimeSpan.FromMilliseconds(300)), "Capacity became available while the gate was held.");
                }
                else
                {
                    observation.Arrived("producer holds the gate while adding to a full collection; consumer needs that gate");
                    try
                    {
                        Require(!items.TryAdd(2, (int)observation.ExperimentLimit.TotalMilliseconds, observation.StopWaiting),
                            "Capacity became available while the gate was held.");
                    }
                    catch (OperationCanceledException) when (observation.StopWaiting.IsCancellationRequested)
                    {
                        // The observer cancels the capacity wait after collection finishes.
                    }
                }
            }
        });

        await blockedProducer.WaitAsync(observation?.ExperimentLimit ?? watchdog);
        Require(await consumer.WaitAsync(watchdog) == 1, "The consumer did not free the initial slot.");
        Console.WriteLine(observation is null
            ? "TryAdd timed out while holding the gate, then Take freed the slot."
            : "TryAdd left the capacity wait, the producer released the gate, and the consumer freed the slot.");
    }

    if (blockProducer == true)
        return;

    items.Add(1);
    Task<bool> repairedProducer = Task.Run(() =>
    {
        LabTrace.Log.Step("collection.producer.adds-outside-gate");
        return items.TryAdd(2, watchdog);
    });
    lock (gate)
    {
        Require(items.TryTake(out int item) && item == 1, "The consumer did not remove the existing item.");
        LabTrace.Log.Step("collection.consumer.freed-slot");
    }
    Require(await repairedProducer.WaitAsync(watchdog), "The add outside the gate did not complete.");
    Require(items.TryTake(out int next) && next == 2, "The repaired producer did not publish its item.");
    LabTrace.Log.Step("collection.add.verified");
    Console.WriteLine("The add outside the gate succeeded and its item became available.");
}

static async Task CheckParallelWorkersAsync(TimeSpan watchdog)
{
    int active = 0;
    int exceededBudget = 0;
    var visited = new int[5];
    var twoEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    using var deadline = new CancellationTokenSource(watchdog);

    Task loop = Parallel.ForEachAsync(
        Enumerable.Range(0, visited.Length),
        new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = deadline.Token },
        async (index, token) =>
        {
            int concurrent = Interlocked.Increment(ref active);
            try
            {
                if (concurrent == 2)
                    twoEntered.TrySetResult();
                if (concurrent > 2)
                    Interlocked.Exchange(ref exceededBudget, 1);

                await release.Task.WaitAsync(token);
                Interlocked.Increment(ref visited[index]);
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        });

    try
    {
        await twoEntered.Task.WaitAsync(deadline.Token);
        Require(Volatile.Read(ref active) == 2, "Expected both allowed iterations to be pending.");
    }
    finally
    {
        release.TrySetResult();
        await loop.WaitAsync(watchdog);
    }
    Require(exceededBudget == 0 && visited.All(count => count == 1), "Iteration budget or coverage changed.");
    Console.WriteLine("ForEachAsync held two bodies pending and covered five items exactly once.");
}

static void Require(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

sealed class SerialScheduler : TaskScheduler, IDisposable
{
    private readonly BlockingCollection<Task> _queue = new();
    private readonly Thread _worker;

    public SerialScheduler()
    {
        _worker = new Thread(Dispatch) { IsBackground = true };
        _worker.Start();
    }

    public int WorkerId => _worker.ManagedThreadId;
    public override int MaximumConcurrencyLevel => 1;

    protected override void QueueTask(Task task) => _queue.Add(task);

    protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;

    protected override IEnumerable<Task> GetScheduledTasks() => _queue.ToArray();

    private void Dispatch()
    {
        foreach (Task task in _queue.GetConsumingEnumerable())
            TryExecuteTask(task);
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        _worker.Join();
        _queue.Dispose();
    }
}
