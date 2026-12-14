using System.Buffers;
using System.Numerics;

internal static partial class Labs
{
    private static void CasBudget()
    {
        int remaining = 12;
        int admitted = 0;
        Parallel.For(0, 200, _ =>
        {
            int snapshot;
            do
            {
                snapshot = Volatile.Read(ref remaining);
                if (snapshot == 0)
                    return;
            } while (Interlocked.CompareExchange(ref remaining, snapshot - 1, snapshot) != snapshot);
            Interlocked.Increment(ref admitted);
        });
        Check(admitted == 12 && remaining == 0, "The cap was exceeded or budget was lost.");
        Console.WriteLine("  12 of 200 attempts admitted; zero remaining.");
    }

    private static async Task HelpingAsync(CancellationToken token)
    {
        var linked = Gate();
        var release = Gate();
        var queue = new HelpingQueue();
        Task original = Task.Run(() => queue.Add(17, () =>
        {
            linked.SetResult();
            release.Task.Wait(token);
        }), token);
        try
        {
            await linked.Task.WaitAsync(token);
            queue.Add(25);
            Check(!original.IsCompleted && queue.Helped == 1, "The later producer must move the lagging tail.");
            Check(queue.TryTake(out int one) && one == 17 && queue.TryTake(out int two) && two == 25,
                "Helping changed FIFO order.");
        }
        finally
        {
            release.TrySetResult();
            await original.WaitAsync(token);
        }
        Check(!queue.TryTake(out _), "Queue should now be empty.");
        Console.WriteLine("  Later producer helped a stalled tail; dequeued 17,25 before first call returned.");
    }

    // Teaching queue. Nodes are garbage-collected and are never put back into the queue.
    private sealed class HelpingQueue
    {
        private sealed class Node(int value)
        {
            public readonly int Value = value;
            public Node? Next;
        }

        private Node _head = new(0);
        private Node _tail;
        private int _helped;

        public HelpingQueue() => _tail = _head;
        public int Helped => Volatile.Read(ref _helped);

        public void Add(int value, Action? afterLink = null)
        {
            var newNode = new Node(value);
            while (true)
            {
                Node tail = Volatile.Read(ref _tail);
                Node? next = Volatile.Read(ref tail.Next);
                if (tail != Volatile.Read(ref _tail))
                    continue;

                if (next is not null)
                {
                    if (Interlocked.CompareExchange(ref _tail, next, tail) == tail)
                        Interlocked.Increment(ref _helped);
                    continue;
                }

                if (Interlocked.CompareExchange(ref tail.Next, newNode, null) is not null)
                    continue;

                afterLink?.Invoke();
                Interlocked.CompareExchange(ref _tail, newNode, tail);
                return;
            }
        }

        public bool TryTake(out int value)
        {
            while (true)
            {
                Node head = Volatile.Read(ref _head);
                Node tail = Volatile.Read(ref _tail);
                Node? next = Volatile.Read(ref head.Next);
                if (head != Volatile.Read(ref _head))
                    continue;
                if (next is null)
                {
                    value = default;
                    return false;
                }
                if (head == tail)
                {
                    Interlocked.CompareExchange(ref _tail, next, tail);
                    continue;
                }
                if (Interlocked.CompareExchange(ref _head, next, head) == head)
                {
                    value = next.Value;
                    return true;
                }
            }
        }
    }

    private static void Reclamation()
    {
        var readers = new Dictionary<int, int> { [1] = 7, [2] = 9 };
        var retired = new[] { (Name: "old", FirstInvisible: 8), (Name: "recent", FirstInvisible: 10) };
        string[] Reclaimable()
        {
            int oldest = readers.Values.DefaultIfEmpty(int.MaxValue).Min();
            return retired.Where(node => oldest >= node.FirstInvisible).Select(node => node.Name).ToArray();
        }

        Check(Reclaimable().Length == 0, "A reader can still hold both generations.");
        readers.Remove(1);
        Check(Reclaimable().SequenceEqual(new[] { "old" }), "Reader 2 still delays recent.");
        readers.Clear();
        Check(Reclaimable().Length == 2, "Both retired nodes can now be reclaimed in the model.");
        Console.WriteLine("  Reclaimable nodes by reader lifetime: 0,1,2.");
    }

    private static async Task BufferLeaseAsync(CancellationToken token)
    {
        var released = Gate();
        using IMemoryOwner<byte> owner = MemoryPool<byte>.Shared.Rent(64);
        Memory<byte> payload = owner.Memory[..64];
        payload.Span.Fill(7);
        Task<int> consumed = SumAfterGateAsync(payload, released.Task, token);
        Check(!consumed.IsCompleted, "Consumer should still borrow the buffer.");
        released.SetResult();
        Check(await consumed == 448, "Premature reuse changed the payload.");
        Console.WriteLine("  64-byte slice consumed before its owner is disposed.");
    }

    private static async Task<int> SumAfterGateAsync(ReadOnlyMemory<byte> data, Task gate, CancellationToken token)
    {
        await gate.WaitAsync(token);
        int sum = 0;
        foreach (byte value in data.Span)
            sum += value;
        return sum;
    }

    private static void VectorSum()
    {
        var values = Enumerable.Range(1, 137).ToArray();
        var accumulator = Vector<int>.Zero;
        int offset = 0;
        for (; offset <= values.Length - Vector<int>.Count; offset += Vector<int>.Count)
            accumulator += new Vector<int>(values, offset);
        int sum = Vector.Sum(accumulator);
        for (; offset < values.Length; offset++)
            sum += values[offset];
        Check(sum == values.Sum() && sum == 9_453, "Vector loop omitted or repeated a value.");
        Console.WriteLine("  Vector and scalar sums match across 137 values, including the tail.");
    }

    private static async Task LostUpdateAsync(CancellationToken token)
    {
        int value = 0;
        var bothRead = Gate();
        int arrivals = 0;
        async Task ReadThenWriteAsync()
        {
            int saved = value;
            if (Interlocked.Increment(ref arrivals) == 2)
                bothRead.SetResult();
            await bothRead.Task.WaitAsync(token);
            value = saved + 1;
        }
        await Task.WhenAll(ReadThenWriteAsync(), ReadThenWriteAsync());
        Check(value == 1, "The controlled history must lose an update.");
        value = 0;
        await Task.WhenAll(Task.Run(() => Interlocked.Increment(ref value), token),
            Task.Run(() => Interlocked.Increment(ref value), token));
        Check(value == 2, "The atomic variant must preserve both increments.");
        Console.WriteLine("  Replayed lost update (1); atomic repair preserved both increments (2).");
    }

    private readonly record struct Operation(int Start, int End, int? Enqueue, int? Dequeued);

    private static bool IsFifoHistory(Operation[] operations)
    {
        bool Search(List<int> queue, HashSet<int> placed)
        {
            if (placed.Count == operations.Length)
                return true;
            for (int id = 0; id < operations.Length; id++)
            {
                Operation current = operations[id];
                if (placed.Contains(id) || operations.Where((op, index) =>
                    !placed.Contains(index) && op.End < current.Start).Any())
                    continue;

                var next = new List<int>(queue);
                if (current.Enqueue is int item)
                    next.Add(item);
                else
                {
                    if ((next.Count == 0 ? null : (int?)next[0]) != current.Dequeued)
                        continue;
                    if (next.Count != 0)
                        next.RemoveAt(0);
                }

                placed.Add(id);
                if (Search(next, placed))
                    return true;
                placed.Remove(id);
            }
            return false;
        }
        return Search([], []);
    }

    private static void HistoryCheck()
    {
        Operation[] valid = [new(1, 5, 10, null), new(2, 4, 20, null), new(6, 7, null, 20)];
        Operation[] invalid = [new(1, 2, 10, null), new(3, 4, 20, null), new(6, 7, null, 20)];
        Check(IsFifoHistory(valid) && !IsFifoHistory(invalid), "Failed to distinguish overlap from real-time order.");
        Console.WriteLine("  Overlapping enqueues allow the observed order; disjoint enqueues forbid it.");
    }
}
