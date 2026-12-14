using System.Reflection;
using System.Runtime.CompilerServices;

internal static class Program
{
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(10);

    private static async Task<int> Main(string[] args)
    {
        switch (args)
        {
            case ["factory"]: await FactoryAsync(); return 0;
            case ["state-machine"]: await StateMachineAsync(); return 0;
            case ["cancellation"]: await CancellationAsync(); return 0;
            case ["async-il"]:
                AsyncIlLab.Print(typeof(Program).GetMethod(nameof(TransformAsync),
                    BindingFlags.Static | BindingFlags.NonPublic)!);
                return 0;
            case ["factory-cancel"]: await FactoryCancellationLab.RunAsync(); return 0;
            case ["clr-threads"]: await ClrThreadLab.RunAsync(); return 0;
            case ["scheduler-turns"]: await BoundaryLabs.SchedulerTurnsAsync(); return 0;
            case ["await-paths"]: await BoundaryLabs.AwaitPathsAsync(); return 0;
            case ["observer"]: await BoundaryLabs.ObserverAsync(); return 0;
            case ["factories"]: await BoundaryLabs.FactoriesAsync(); return 0;
            case ["aba"]: BoundaryLabs.Aba(); return 0;
            case ["service-bound"]: BoundaryLabs.ServiceBound(); return 0;
            case ["two-slots"]: await BoundaryLabs.TwoSlotsAsync(); return 0;
            default:
                Console.Error.WriteLine("Additional labs: scheduler-turns, await-paths, observer, factories, aba, two-slots, service-bound.");
                Console.Error.WriteLine("Choose factory, state-machine, cancellation, async-il, factory-cancel, or clr-threads.");
                return 2;
        }
    }

    private static async Task FactoryAsync()
    {
        var pair = new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default, maxConcurrencyLevel: 1);
        var lane = pair.ExclusiveScheduler;
        var factory = new TaskFactory(CancellationToken.None,
            TaskCreationOptions.DenyChildAttach, TaskContinuationOptions.None, lane);

        var cold = new Task<bool>(() => ReferenceEquals(TaskScheduler.Current, lane));
        TaskStatus beforeStart = cold.Status;
        cold.Start(lane);
        bool coldLane = await cold.WaitAsync(Watchdog);
        Require(beforeStart == TaskStatus.Created && coldLane, "Explicit Start did not use the lane.");
        Console.WriteLine($"new Task: before Start={beforeStart}; after Start(lane) used lane={coldLane}");

        Task<string> named = factory.StartNew(static state => $"job {((Job)state!).Number}", new Job(7));
        Require(await named.WaitAsync(Watchdog) == "job 7", "State argument was lost.");
        Console.WriteLine("configured factory: static delegate received job 7");

        var choices = await factory.StartNew(() =>
        {
            Task<bool> ambient = Task.Factory.StartNew(() => ReferenceEquals(TaskScheduler.Current, lane));
            Task<bool> explicitDefault = Task.Run(() => ReferenceEquals(TaskScheduler.Current, TaskScheduler.Default));
            return (ambient, explicitDefault);
        }).WaitAsync(Watchdog);

        bool inheritedLane = await choices.ambient.WaitAsync(Watchdog);
        bool runDefault = await choices.explicitDefault.WaitAsync(Watchdog);
        Require(inheritedLane && runDefault, "Unexpected scheduler selection.");
        Console.WriteLine($"nested submission: StartNew inherited lane={inheritedLane}; Task.Run used Default={runDefault}");

        var gate = Gate<int>();
        Task<Task<int>> outer = factory.StartNew(async () =>
        {
            int data = await gate.Task.ConfigureAwait(false);
            return data + 1;
        });
        Task<int> logical = outer.Unwrap();
        Task<int> inner = await outer.WaitAsync(Watchdog);
        Require(!inner.IsCompleted && !logical.IsCompleted, "Inner lifetime ended before the gate.");
        bool anotherJobRan = await factory.StartNew(() =>
            ReferenceEquals(TaskScheduler.Current, lane)).WaitAsync(Watchdog);
        Require(anotherJobRan, "The lane did not accept another task.");
        Console.WriteLine("outer completed; inner and unwrapped pending; another lane job ran");
        gate.SetResult(41);
        Require(await logical.WaitAsync(Watchdog) == 42, "Unwrapped result was wrong.");
        Console.WriteLine("released gate; unwrapped result=42");

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        int executions = 0;
        var prevented = factory.StartNew(() => Interlocked.Increment(ref executions),
            canceled.Token, TaskCreationOptions.DenyChildAttach, lane);
        await ObserveExceptionAsync<OperationCanceledException>(prevented);
        Require(prevented.IsCanceled && executions == 0, "Canceled submission ran.");
        Console.WriteLine($"pre-canceled submission: status={prevented.Status}; delegate runs={executions}");

        pair.Complete();
        await pair.Completion.WaitAsync(Watchdog);
    }

    private static async Task StateMachineAsync()
    {
        MethodInfo method = typeof(Program).GetMethod(nameof(TransformAsync),
            BindingFlags.Static | BindingFlags.NonPublic)!;
        Type machine = method.GetCustomAttribute<AsyncStateMachineAttribute>()!.StateMachineType;
        var fields = machine.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Require(machine.IsValueType && fields.Any(f => f.FieldType == typeof(int) && f.Name.Contains("carry")),
            "Expected Release lowering with a lifted local.");
        Console.WriteLine($"generated {machine.Name}; value type={machine.IsValueType}");
        foreach (FieldInfo field in fields.OrderBy(f => f.Name, StringComparer.Ordinal))
            Console.WriteLine($"  {field.Name} : {FieldTypeName(field.FieldType)}");

        Task<int> ready = TransformAsync(Task.FromResult(2), 20);
        Require(ready.IsCompletedSuccessfully && await ready == 42, "The complete input should take the inline path.");
        Console.WriteLine("ready input: returned task already complete; result=42");

        var gate = Gate<int>();
        Task<int> pending = TransformAsync(gate.Task, 20);
        Require(!pending.IsCompleted, "A closed gate should suspend the invocation.");
        Console.WriteLine("closed gate: returned task pending");
        gate.SetResult(2);
        Require(await pending.WaitAsync(Watchdog) == 42, "The resumed method lost its local.");
        Console.WriteLine("released gate: lifted local=40; resumed result=42");

        var faultGate = Gate<int>();
        Task<int> faulted = TransformAsync(faultGate.Task, 20);
        faultGate.SetException(new InvalidOperationException("fixture fault"));
        await ObserveExceptionAsync<InvalidOperationException>(faulted);
        Require(faulted.IsFaulted, "Exceptional await should fault the returned task.");
        Console.WriteLine($"await input faults: returned task={faulted.Status}");

        using var source = new CancellationTokenSource();
        var cancelGate = Gate<int>();
        Task<int> canceled = TransformAsync(cancelGate.Task, 20);
        source.Cancel();
        cancelGate.SetCanceled(source.Token);
        OperationCanceledException error = await ObserveExceptionAsync<OperationCanceledException>(canceled);
        Require(canceled.IsCanceled && error.CancellationToken == source.Token, "Cancellation token was lost.");
        Console.WriteLine($"await input cancels: returned task={canceled.Status}; token preserved=True");
    }

    private static async Task<int> TransformAsync(Task<int> gate, int seed)
    {
        int carry = checked(seed * 2);
        int increment = await gate.ConfigureAwait(false);
        return checked(carry + increment);
    }

    private static async Task CancellationAsync()
    {
        using var request = new CancellationTokenSource();
        using var shutdown = new CancellationTokenSource();
        using var child = CancellationTokenSource.CreateLinkedTokenSource(request.Token, shutdown.Token);
        CancellationToken copy = child.Token;
        int caller = Environment.CurrentManagedThreadId;
        int callbackThread = -1;
        using var registered = copy.Register(() => callbackThread = Environment.CurrentManagedThreadId);
        request.Cancel();
        bool callbackOnCaller = callbackThread == caller;
        Require(copy.IsCancellationRequested && !shutdown.IsCancellationRequested && callbackOnCaller,
            "Unexpected linked notification.");
        Console.WriteLine("request -> linked child=True; sibling shutdown=False; Cancel callback used caller=True");
        int lateThread = -1;
        using var late = copy.Register(() => lateThread = Environment.CurrentManagedThreadId);
        Require(lateThread == caller, "Late registration did not finish on the registering thread.");
        Console.WriteLine("Register after cancellation: callback ran before Register returned");

        using var source = new CancellationTokenSource();
        using var release = new ManualResetEventSlim(false);
        var started = Gate<bool>();
        var registration = source.Token.Register(() =>
        {
            started.SetResult(true);
            if (!release.Wait(Watchdog))
                throw new TimeoutException("Lab did not release the cancellation callback.");
        });
        Task notification = source.CancelAsync();
        try
        {
            Require(source.IsCancellationRequested, "The cancellation signal is already supposed to be set.");
            await started.Task.WaitAsync(Watchdog);
            Task deregister = registration.DisposeAsync().AsTask();
            Require(!notification.IsCompleted && !deregister.IsCompleted, "Callback has not finished yet.");
            Console.WriteLine("CancelAsync: signal set; callback running; notification and disposal pending");
            Task repeated = source.CancelAsync();
            Require(repeated.IsCompletedSuccessfully && !notification.IsCompleted,
                "Expected the original notification to remain pending.");
            Console.WriteLine("second CancelAsync returned completed while first notification was pending");
            release.Set();
            await Task.WhenAll(notification, deregister).WaitAsync(Watchdog);
            Console.WriteLine("callback returned; notification and registration disposal completed");
        }
        finally
        {
            release.Set();
            await registration.DisposeAsync();
        }

        using var observer = new CancellationTokenSource();
        var operation = Gate<int>();
        Task<int> wait = operation.Task.WaitAsync(observer.Token);
        observer.Cancel();
        await ObserveExceptionAsync<OperationCanceledException>(wait);
        Require(wait.IsCanceled && !operation.Task.IsCompleted, "Only the wait should have canceled.");
        operation.SetResult(42);
        Require(await operation.Task == 42, "Operation should still be able to complete.");
        Console.WriteLine("observer canceled its wait; underlying operation later returned 42");

        using var owner = new CancellationTokenSource();
        CancellationToken ownToken = owner.Token;
        Task acknowledged = Task.Run(() =>
        {
            owner.Cancel();
            ownToken.ThrowIfCancellationRequested();
        }, ownToken);
        await ObserveExceptionAsync<OperationCanceledException>(acknowledged);

        Task mismatch = Task.Run(() => request.Token.ThrowIfCancellationRequested());
        await ObserveExceptionAsync<OperationCanceledException>(mismatch);
        Require(acknowledged.IsCanceled && mismatch.IsFaulted, "Expected different delegate-task states.");
        Console.WriteLine($"delegate task: associated requested token={acknowledged.Status}; foreign token={mismatch.Status}");
    }

    private static string FieldTypeName(Type type)
    {
        if (!type.IsGenericType)
            return type.Name;
        return $"{type.Name.Split((char)96)[0]}<{string.Join(", ", type.GetGenericArguments().Select(t => t.Name))}>";
    }

    private static TaskCompletionSource<T> Gate<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task<TException> ObserveExceptionAsync<TException>(Task task) where TException : Exception
    {
        try
        {
            await task.WaitAsync(Watchdog);
        }
        catch (TException error)
        {
            return error;
        }
        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed record Job(int Number);
}
