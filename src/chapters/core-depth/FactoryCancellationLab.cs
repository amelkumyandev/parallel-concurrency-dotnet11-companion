internal static class FactoryCancellationLab
{
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(10);

    public static async Task RunAsync()
    {
        await BeforeEntryAsync(cancelBeforeSubmission: true);
        await BeforeEntryAsync(cancelBeforeSubmission: false);
        await ConstructorControlAsync();
        await AfterEntryAsync(acknowledge: true);
        await AfterEntryAsync(acknowledge: false);
    }

    private static async Task BeforeEntryAsync(bool cancelBeforeSubmission)
    {
        using var source = new CancellationTokenSource();
        var scheduler = new ManualScheduler();
        var factory = CreateFactory(source.Token, scheduler);
        int runs = 0;
        if (cancelBeforeSubmission)
            source.Cancel();

        Task task = factory.StartNew(() => { Interlocked.Increment(ref runs); });
        if (!cancelBeforeSubmission)
        {
            Require(task.Status == TaskStatus.WaitingToRun, "The task should be queued before the signal.");
            Console.WriteLine($"queued case before signal: task={task.Status}; queue={scheduler.QueueCount}");
            source.Cancel();
        }

        string label = cancelBeforeSubmission ? "pre-canceled submission" : "cancel while queued";
        Require(source.IsCancellationRequested && task.Status == TaskStatus.WaitingToRun &&
            scheduler.QueueCount == 1 && scheduler.DequeueRequests == 0, "Expected entry-time cancellation.");
        Console.WriteLine($"{label}: token=True; task={task.Status}; queue=1");
        scheduler.RunOne();
        await ObserveCanceledAsync(task, source.Token);
        Require(runs == 0 && scheduler.QueueCount == 0 && scheduler.DequeueRequests == 0,
            "Dispatch should skip the delegate without requesting dequeue.");
        Console.WriteLine($"after dispatch: task={task.Status}; delegate runs={runs}; " +
                          $"TryDequeue calls={scheduler.DequeueRequests}");
    }

    private static async Task ConstructorControlAsync()
    {
        using var source = new CancellationTokenSource();
        var scheduler = new ManualScheduler();
        int runs = 0;
        var task = new Task(() => { Interlocked.Increment(ref runs); }, source.Token);
        task.Start(scheduler);
        Require(scheduler.QueueCount == 1, "Constructor control should also begin in the queue.");
        source.Cancel();
        await ObserveCanceledAsync(task, source.Token);
        Require(runs == 0 && scheduler.QueueCount == 0 && scheduler.DequeueRequests == 1,
            "The registered cancellation callback should remove this queued task.");
        Console.WriteLine($"new Task control: task={task.Status}; queue=0; TryDequeue calls=1; runs=0");
    }

    private static async Task AfterEntryAsync(bool acknowledge)
    {
        using var source = new CancellationTokenSource();
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var scheduler = new ManualScheduler();
        CancellationToken token = source.Token;
        Task task = CreateFactory(token, scheduler).StartNew(() =>
        {
            entered.Set();
            Require(release.Wait(Watchdog), "Observer did not open the gate.");
            if (acknowledge)
                token.ThrowIfCancellationRequested();
        });

        var executor = new Thread(scheduler.RunOne) { IsBackground = true };
        executor.Start();
        try
        {
            Require(entered.Wait(Watchdog), "The delegate did not enter.");
            Require(task.Status == TaskStatus.Running, "The entered delegate keeps the task running.");
            source.Cancel();
            Require(source.IsCancellationRequested && task.Status == TaskStatus.Running,
                "The request should leave a running delegate in control.");
            string label = acknowledge ? "checkpoint throws" : "returns normally";
            Console.WriteLine($"after entry ({label}): token=True; task={task.Status}; gate closed");
        }
        finally
        {
            release.Set();
            Require(executor.Join(Watchdog), "The executor did not exit.");
        }

        if (acknowledge)
        {
            await ObserveCanceledAsync(task, token);
            Console.WriteLine($"after gate (same token thrown): task={task.Status}; token matched=True");
        }
        else
        {
            await task.WaitAsync(Watchdog);
            Require(task.IsCompletedSuccessfully, "A normal return should succeed.");
            Console.WriteLine($"after gate (normal return): task={task.Status}");
        }
    }

    private static TaskFactory CreateFactory(CancellationToken token, TaskScheduler scheduler) =>
        new(token, TaskCreationOptions.DenyChildAttach, TaskContinuationOptions.None, scheduler);

    private static async Task ObserveCanceledAsync(Task task, CancellationToken expected)
    {
        try
        {
            await task.WaitAsync(Watchdog);
        }
        catch (OperationCanceledException e) when (task.IsCanceled && e.CancellationToken == expected)
        {
            return;
        }
        throw new InvalidOperationException("Expected cancellation with the associated token.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed class ManualScheduler : TaskScheduler
    {
        private readonly LinkedList<Task> queue = new();
        private int dequeueRequests;

        public int QueueCount { get { lock (queue) return queue.Count; } }
        public int DequeueRequests { get { lock (queue) return dequeueRequests; } }

        protected override void QueueTask(Task task)
        {
            lock (queue)
                queue.AddLast(task);
        }

        protected override bool TryDequeue(Task task)
        {
            lock (queue)
            {
                dequeueRequests++;
                return queue.Remove(task);
            }
        }

        protected override IEnumerable<Task> GetScheduledTasks()
        {
            lock (queue)
                return queue.ToArray();
        }

        protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;

        public void RunOne()
        {
            Task task;
            lock (queue)
            {
                task = queue.First?.Value ?? throw new InvalidOperationException("No queued task.");
                queue.RemoveFirst();
            }
            Require(TryExecuteTask(task), "Task runtime did not accept execution.");
        }
    }
}
