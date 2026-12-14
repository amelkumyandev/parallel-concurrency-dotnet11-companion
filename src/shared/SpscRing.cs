// The producer owns _tail. The consumer owns _head.
sealed class SpscRing
{
    private readonly int[] _slots;
    private readonly int _mask;
    private long _head;
    private long _tail;

    public SpscRing(int capacity, long initialPosition)
    {
        if (capacity < 1 || (capacity & (capacity - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(capacity));

        _slots = new int[capacity];
        _mask = capacity - 1;
        _head = _tail = initialPosition;
    }

    public bool TryWrite(int item)
    {
        long tail = _tail;
        long observedHead = Volatile.Read(ref _head);
        if (unchecked(tail - observedHead) == _slots.Length)
            return false;

        _slots[(int)(tail & _mask)] = item;
        Volatile.Write(ref _tail, unchecked(tail + 1));
        return true;
    }

    public bool TryRead(out int item)
    {
        long head = _head;
        if (head == Volatile.Read(ref _tail))
        {
            item = default;
            return false;
        }

        item = _slots[(int)(head & _mask)];
        Volatile.Write(ref _head, unchecked(head + 1));
        return true;
    }
}
