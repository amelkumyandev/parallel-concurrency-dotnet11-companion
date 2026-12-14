using System.Collections.Concurrent;
using System.Threading.Tasks.Dataflow;

using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(15));
CancellationToken stop = watchdog.Token;

CheckRing();
await CheckQueueOrderAsync(stop);
await CheckTaskCompositionAsync(stop);
await CheckTransformAsync(ordered: true, stop);
await CheckTransformAsync(ordered: false, stop);
await CheckPropagatedFaultAsync(stop);

static void CheckRing()
{
    var ring = new LockedRing<string?>(2);
    Require(ring.TryEnqueue(null) && ring.TryEnqueue("B"), "First two writes must fit.");
    Require(!ring.TryEnqueue("rejected"), "A full ring must reject a write.");
    Require(ring.TryDequeue(out var first) && first is null, "Null is a valid payload.");
    Require(ring.TryEnqueue("C"), "The freed slot must be reusable.");
    Require(ring.TryDequeue(out var second) && second == "B", "B must precede C.");
    Require(ring.TryDequeue(out var third) && third == "C", "Wraparound must preserve C.");
    Require(!ring.TryDequeue(out _), "An empty ring must reject a read.");
    Console.WriteLine("Locked ring: full, wrap, null payload, FIFO, and empty verified.");
}

static async Task CheckQueueOrderAsync(CancellationToken stop)
{
    const int itemsPerWriter = 2_048;
    var queue = new ConcurrentQueue<(int Writer, int Sequence)>();
    var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var writers = new Task[2];
    for (int writer = 0; writer < writers.Length; writer++)
    {
        int currentWriter = writer;
        writers[writer] = Task.Run(async () =>
        {
            await ready.Task.WaitAsync(stop);
            for (int i = 0; i < itemsPerWriter; i++)
            {
                stop.ThrowIfCancellationRequested();
                queue.Enqueue((currentWriter, i));
            }
        }, stop);
    }

    ready.SetResult();
    await Task.WhenAll(writers).WaitAsync(stop);
    var nextExpected = new int[writers.Length];
    while (queue.TryDequeue(out var item))
    {
        Require(item.Sequence == nextExpected[item.Writer]++, "A writer's FIFO order was violated.");
    }

    Require(nextExpected.All(count => count == itemsPerWriter), "The queue lost items.");
    Console.WriteLine("ConcurrentQueue: 4,096 items drained with each producer's FIFO order intact.");
}

static async Task CheckTaskCompositionAsync(CancellationToken stop)
{
    var returnLast = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
    var failFirst = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
    Task<Task<int>> winner = Task.WhenAny(returnLast.Task, failFirst.Task);
    Task<int[]> join = Task.WhenAll(returnLast.Task, failFirst.Task);
    await using var completions = Task.WhenEach(returnLast.Task, failFirst.Task).GetAsyncEnumerator(stop);

    failFirst.SetException(new FixtureFault("fast failure"));
    Require(ReferenceEquals(await winner.WaitAsync(stop), failFirst.Task), "WhenAny must identify the faulted winner.");
    Require(winner.IsCompletedSuccessfully && !join.IsCompleted, "The race may succeed while its join is pending.");
    Require(await completions.MoveNextAsync() && ReferenceEquals(completions.Current, failFirst.Task),
        "WhenEach must yield the first completed task.");
    await ExpectFaultAsync(completions.Current, stop);

    returnLast.SetResult(42);
    Require(await completions.MoveNextAsync() && await completions.Current == 42, "The success must be yielded next.");
    Require(!await completions.MoveNextAsync(), "The completion stream must end after both tasks.");
    await ExpectFaultAsync(join, stop);
    Console.WriteLine("Task composition: faulted winner, pending join, ordered observations, and final join fault verified.");
}

static async Task CheckTransformAsync(bool ordered, CancellationToken stop)
{
    using var scenario = CancellationTokenSource.CreateLinkedTokenSource(stop);
    CancellationToken cancellation = scenario.Token;
    var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var secondBodyReturned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var block = new TransformBlock<int, int>(async item =>
    {
        if (item == 0)
        {
            await releaseFirst.Task.WaitAsync(cancellation);
        }

        if (item == 1)
        {
            secondBodyReturned.SetResult();
        }

        return item;
    }, new ExecutionDataflowBlockOptions
    {
        BoundedCapacity = 2,
        MaxDegreeOfParallelism = 2,
        EnsureOrdered = ordered,
        CancellationToken = cancellation
    });

    try
    {
        Require(await block.SendAsync(0, cancellation), "Zero must be accepted.");
        Require(await block.SendAsync(1, cancellation), "One must be accepted.");
        await secondBodyReturned.Task.WaitAsync(cancellation);
        Require(!block.Post(99), "Post must decline immediately at full capacity.");
        Task<bool> third = block.SendAsync(2, cancellation);
        Require(!third.IsCompleted, "The third send must wait for capacity.");

        if (ordered)
        {
            Require(!block.TryReceive(out _), "One must wait for zero when output order is enabled.");
            releaseFirst.SetResult();
            Require(await block.ReceiveAsync(cancellation) == 0, "Zero must be first.");
            Require(await third.WaitAsync(cancellation), "Consuming output must admit the postponed send.");
            Require(await block.ReceiveAsync(cancellation) == 1, "One must be second.");
        }
        else
        {
            Require(await block.ReceiveAsync(cancellation) == 1, "One can be consumed while zero remains gated.");
            Require(await third.WaitAsync(cancellation), "Consuming output must admit the postponed send.");
            Require(await block.ReceiveAsync(cancellation) == 2, "Two can also pass the gated item.");
            releaseFirst.SetResult();
        }

        block.Complete();
        Require(await block.ReceiveAsync(cancellation) == (ordered ? 2 : 0), "Unexpected final message.");
        await block.Completion.WaitAsync(cancellation);
        Console.WriteLine(ordered
            ? "Dataflow ordered: 0,1,2; full output retention held the next send."
            : "Dataflow unordered: 1,2,0; consuming one admitted the next send.");
    }
    finally
    {
        scenario.Cancel();
    }
}

static async Task CheckPropagatedFaultAsync(CancellationToken stop)
{
    var source = new TransformBlock<int, int>((Func<int, int>)(_ => throw new FixtureFault("conversion")));
    int consumed = 0;
    var sink = new ActionBlock<int>(_ => Interlocked.Increment(ref consumed));
    using var link = source.LinkTo(sink, new DataflowLinkOptions { PropagateCompletion = true });
    Require(await source.SendAsync(0, stop), "The failing input must have been accepted.");
    source.Complete();
    await ExpectFaultAsync(source.Completion, stop);
    await ExpectFaultAsync(sink.Completion, stop);
    Require(consumed == 0, "There must be no output for the failed conversion.");
    Console.WriteLine("Dataflow fault: accepted input faulted the transform and the linked sink.");
}

static async Task ExpectFaultAsync(Task task, CancellationToken stop)
{
    try
    {
        await task.WaitAsync(stop);
        throw new InvalidOperationException("The task should have faulted.");
    }
    catch (Exception error) when (error is FixtureFault ||
        error is AggregateException aggregate && aggregate.Flatten().InnerExceptions.All(e => e is FixtureFault))
    {
        return;
    }
}

static void Require(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

sealed class LockedRing<T>
{
    private readonly T[] _items;
    private readonly Lock _gate = new();
    private int _head;
    private int _tail;
    private int _count;

    public LockedRing(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _items = new T[capacity];
    }

    public bool TryEnqueue(T item)
    {
        lock (_gate)
        {
            if (_count == _items.Length)
            {
                return false;
            }

            _items[_tail] = item;
            _tail = (_tail + 1) % _items.Length;
            _count++;
            return true;
        }
    }

    public bool TryDequeue([System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out T item)
    {
        lock (_gate)
        {
            if (_count == 0)
            {
                item = default;
                return false;
            }

            item = _items[_head];
            _items[_head] = default!;
            _head = (_head + 1) % _items.Length;
            _count--;
            return true;
        }
    }
}

sealed class FixtureFault(string message) : Exception(message);
