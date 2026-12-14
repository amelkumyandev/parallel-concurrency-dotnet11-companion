using System.Threading.Channels;

using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
CancellationToken token = deadline.Token;

await CheckPublicationAsync(token);
Console.WriteLine("Chapter 6: payload observed after acquire");
await CheckPermitsAsync(token);
Console.WriteLine("Chapter 11: permit accounting preserved");
await CheckTaskOutcomesAsync(token);
Console.WriteLine("Chapter 13: completion order and all outcomes verified");
await CheckWaitOwnershipAsync(token);
Console.WriteLine("Chapter 15: canceled wait, child completed under its owner");
CheckReduction();
Console.WriteLine("Chapter 17: partition coverage and rounding example verified");
CheckConditionalCounter();
Console.WriteLine("Chapter 20: bounded counter accounted for all attempts");
await CheckHandoffsAsync(token);
Console.WriteLine("Chapters 19 and 34: bounded handoff, rollover, and FIFO verified");

static async Task CheckPublicationAsync(CancellationToken token)
{
    Payload? payload = null;
    int ready = 0;

    Task<int> consumer = Task.Run(() =>
    {
        var spin = new SpinWait();
        while (Volatile.Read(ref ready) == 0)
        {
            token.ThrowIfCancellationRequested();
            spin.SpinOnce();
        }
        return payload!.Reading;
    }, token);

    payload = new Payload(21);
    Volatile.Write(ref ready, 1);
    Require(await consumer.WaitAsync(token) == 21, "Publication produced the wrong payload.");
}

static async Task CheckPermitsAsync(CancellationToken token)
{
    using var gate = new SemaphoreSlim(0, 1);
    using var before = CancellationTokenSource.CreateLinkedTokenSource(token);
    Task pending = UsePermitAsync(gate, () => throw new InvalidOperationException("Unexpected admission."), before.Token);
    before.Cancel();
    await ExpectCancellationAsync(pending);
    Require(gate.CurrentCount == 0, "A waiter returned a permit it never acquired.");

    gate.Release();
    using var after = CancellationTokenSource.CreateLinkedTokenSource(token);
    Task admitted = UsePermitAsync(gate, () =>
    {
        after.Cancel();
        after.Token.ThrowIfCancellationRequested();
    }, after.Token);
    await ExpectCancellationAsync(admitted);
    Require(gate.CurrentCount == 1, "Cancellation after admission leaked a permit.");
}

static async Task UsePermitAsync(SemaphoreSlim gate, Action action, CancellationToken token)
{
    await gate.WaitAsync(token);
    try
    {
        action();
    }
    finally
    {
        gate.Release();
    }
}

static async Task CheckTaskOutcomesAsync(CancellationToken token)
{
    var first = NewCompletion();
    var second = NewCompletion();
    var third = NewCompletion();
    Task<int>[] children = [first.Task, second.Task, third.Task];
    Task<Task<int>> next = Task.WhenAny(children);
    Task<int[]> joined = Task.WhenAll(children);
    var expectedFault = new FormatException("Fixture failure.");

    second.SetResult(2);
    bool secondCompletedFirst = await next.WaitAsync(token) == second.Task;
    first.SetException(expectedFault);
    third.SetCanceled();

    try
    {
        await joined.WaitAsync(token);
        throw new InvalidOperationException("A faulted child was not reported by the join.");
    }
    catch (FormatException exception) when (ReferenceEquals(exception, expectedFault))
    {
        Require(secondCompletedFirst, "The wrong child completed first.");
        Require(joined.Exception?.InnerExceptions.Contains(expectedFault) == true && third.Task.IsCanceled,
            "The composition did not preserve child dispositions.");
    }
}

static async Task CheckWaitOwnershipAsync(CancellationToken token)
{
    var child = NewCompletion();
    using var waiter = CancellationTokenSource.CreateLinkedTokenSource(token);
    Task<int> wait = child.Task.WaitAsync(waiter.Token);

    waiter.Cancel();
    await ExpectCancellationAsync(wait);
    Require(!child.Task.IsCompleted, "Stopping the caller's wait changed the child's outcome.");

    child.SetResult(19);
    Require(await child.Task.WaitAsync(token) == 19, "The owner did not observe the child's result.");
}

static void CheckReduction()
{
    foreach (int count in new[] { 0, 1, 13, 1024 })
    {
        int[] input = Enumerable.Range(1, count).ToArray();
        var slices = new long[4];
        Parallel.For(0, slices.Length, partition =>
        {
            int start = partition * input.Length / slices.Length;
            int end = (partition + 1) * input.Length / slices.Length;
            long total = 0;
            for (int i = start; i < end; i++)
                total = checked(total + input[i]);
            slices[partition] = total;
        });
        long expected = (long)count * (count + 1) / 2;
        Require(slices.Sum() == expected, $"Incorrect partitioned sum at length {count}.");
    }

    double[] values = [1e16, 1, -1e16, 1];
    double sequential = 0;
    foreach (double value in values)
        sequential += value;

    double paired = (values[0] + values[1]) + (values[2] + values[3]);
    Require(sequential == 1 && paired == 0, "The rounding demonstration produced an unexpected result.");
}

static void CheckConditionalCounter()
{
    int remaining = 128;
    int successes = 0;
    Parallel.For(0, 512, _ =>
    {
        if (TryDecrement(ref remaining))
            Interlocked.Increment(ref successes);
    });
    Require(remaining == 0 && successes == 128, "The counter lost a permit or went below zero.");
}

static bool TryDecrement(ref int remaining)
{
    while (true)
    {
        int observed = Volatile.Read(ref remaining);
        if (observed == 0)
            return false;
        if (Interlocked.CompareExchange(ref remaining, observed - 1, observed) == observed)
            return true;
    }
}

static async Task CheckHandoffsAsync(CancellationToken token)
{
    const int capacity = 4;
    var ring = new SpscRing(capacity, long.MaxValue - 2);
    var channel = Channel.CreateBounded<int>(new BoundedChannelOptions(capacity)
    {
        SingleReader = true,
        SingleWriter = true,
        FullMode = BoundedChannelFullMode.Wait,
    });

    for (int batch = 0; batch < 16; batch++)
    {
        for (int i = 0; i < capacity; i++)
        {
            int item = batch * capacity + i;
            Require(ring.TryWrite(item) && channel.Writer.TryWrite(item), "The handoff declined a free slot.");
        }
        Require(!ring.TryWrite(-1) && !channel.Writer.TryWrite(-1), "The handoff admitted beyond capacity.");

        for (int i = 0; i < capacity; i++)
        {
            int expected = batch * capacity + i;
            Require(ring.TryRead(out int fromRing) && fromRing == expected, "Ring order changed.");
            Require(channel.Reader.TryRead(out int fromChannel) && fromChannel == expected, "Channel order changed.");
        }
        Require(!ring.TryRead(out _) && !channel.Reader.TryRead(out _), "The handoff returned an extra item.");
    }
    channel.Writer.Complete();
    await channel.Reader.Completion.WaitAsync(token);

    const int count = 5000;
    Task producer = Task.Run(async () =>
    {
        for (int item = 0; item < count; item++)
        {
            while (!ring.TryWrite(item))
            {
                token.ThrowIfCancellationRequested();
                await Task.Yield();
            }
        }
    }, token);
    Task consumer = Task.Run(async () =>
    {
        for (int expected = 0; expected < count; expected++)
        {
            int item;
            while (!ring.TryRead(out item))
            {
                token.ThrowIfCancellationRequested();
                await Task.Yield();
            }
            Require(item == expected, "Concurrent ring handoff lost FIFO order.");
        }
    }, token);
    await Task.WhenAll(producer, consumer).WaitAsync(token);
    Require(!ring.TryRead(out _), "The concurrent ring retained an extra item.");
}

static TaskCompletionSource<int> NewCompletion() => new(TaskCreationOptions.RunContinuationsAsynchronously);

static async Task ExpectCancellationAsync(Task task)
{
    try
    {
        await task;
        throw new InvalidOperationException("The fixture expected cancellation.");
    }
    catch (OperationCanceledException) when (task.IsCanceled)
    {
    }
}

static void Require(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

sealed record Payload(int Reading);

