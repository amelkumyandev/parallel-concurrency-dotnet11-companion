using System.Buffers;
using System.IO.Pipelines;
using System.Threading.Channels;

using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
CancellationToken token = deadline.Token;

CheckDag();
CheckChannelDispositions();
await CheckFramesAsync(token);
await CheckAdmissionRaceAsync(token);
CheckDestinationProtocol();

static void CheckDag()
{
    int[] costs = [3, 2, 1];
    int[][] predecessors = [[], [], [0, 1]];
    long[] finish = new long[costs.Length];
    for (int v = 0; v < costs.Length; v++)
    {
        long predecessorFinish = 0;
        foreach (int u in predecessors[v])
        {
            Require(u >= 0 && u < v, "Expected topologically ordered predecessors.");
            predecessorFinish = Math.Max(predecessorFinish, finish[u]);
        }
        finish[v] = checked(predecessorFinish + costs[v]);
    }

    Require(costs.Sum() == 6 && finish.SequenceEqual([3L, 2L, 4L]), "Incorrect work or span.");
    Console.WriteLine("Chapter 2: work 6, span 4, two-processor lower bound 4.");
}

static void CheckChannelDispositions()
{
    var rejected = Channel.CreateBounded<int>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.Wait,
    });
    Require(rejected.Writer.TryWrite(1) && !rejected.Writer.TryWrite(2), "Expected immediate rejection when full.");
    Require(rejected.Reader.TryRead(out int kept) && kept == 1, "Expected the admitted item.");

    var dropped = new List<int>();
    var dropWriter = Channel.CreateBounded(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
    }, itemDropped: (int item) => dropped.Add(item));
    Require(dropWriter.Writer.TryWrite(1) && dropWriter.Writer.TryWrite(2), "Expected the drop policy to handle both writes.");
    Require(dropped.SequenceEqual([2]), "Expected the drop callback for the incoming item.");
    Require(dropWriter.Reader.TryRead(out kept) && kept == 1, "Expected the original item to remain.");
    Console.WriteLine("Chapter 23: immediate rejection and successful TryWrite with an explicit drop distinguished.");
}

static async Task CheckFramesAsync(CancellationToken token)
{
    var pipe = new Pipe();
    var frames = new List<byte[]>();
    try
    {
        await pipe.Writer.WriteAsync(new byte[] { 0 }, token);
        await ReadBatchAsync(pipe.Reader, frames, token);
        Require(frames.Count == 0, "A split header yielded a frame.");

        await pipe.Writer.WriteAsync(new byte[] { 4, 10, 20 }, token);
        await ReadBatchAsync(pipe.Reader, frames, token);
        Require(frames.Count == 0, "A partial payload yielded a frame.");

        await pipe.Writer.WriteAsync(new byte[] { 30, 40, 0, 1, 50 }, token);
        await ReadBatchAsync(pipe.Reader, frames, token);
        Require(frames.Count == 2 && frames[0].SequenceEqual(new byte[] { 10, 20, 30, 40 })
            && frames[1].SequenceEqual(new byte[] { 50 }), "Unexpected coalesced frame payloads.");
    }
    finally
    {
        await pipe.Writer.CompleteAsync();
        await pipe.Reader.CompleteAsync();
    }
    Console.WriteLine("Chapter 24: split header and payload plus two coalesced frames verified.");
}

static async Task ReadBatchAsync(PipeReader reader, List<byte[]> frames, CancellationToken token)
{
    ReadResult read = await reader.ReadAsync(token);
    ReadOnlySequence<byte> buffer = read.Buffer;
    SequencePosition consumed = buffer.Start;
    try
    {
        ParseFrames(buffer, frames, ref consumed);
    }
    finally
    {
        reader.AdvanceTo(consumed, buffer.End);
    }
}

static void ParseFrames(ReadOnlySequence<byte> buffer, List<byte[]> frames, ref SequencePosition consumed)
{
    var cursor = new SequenceReader<byte>(buffer);
    while (cursor.TryReadBigEndian(out short length))
    {
        if (length is < 0 or > 16)
            throw new InvalidDataException("Frame length is outside the fixture's limit.");
        if (cursor.Remaining < length)
            return;

        // Transfer owned data before advancing the pipe.
        frames.Add(buffer.Slice(cursor.Position, length).ToArray());
        cursor.Advance(length);
        consumed = cursor.Position;
    }
}

static async Task CheckAdmissionRaceAsync(CancellationToken token)
{
    foreach (bool repair in new[] { false, true })
    {
        var state = new Admission();
        var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> submit = Task.Run(async () =>
        {
            bool open = state.IsOpen();
            observed.SetResult();
            await proceed.Task.WaitAsync(token);
            return open && state.Commit(7, requireOpenAtCommit: repair);
        }, token);

        await observed.Task.WaitAsync(token);
        int[] drained = state.StopAndDrain();
        proceed.SetResult();
        bool accepted = await submit.WaitAsync(token);
        Require(drained.Length == 0 && accepted == !repair, "Unexpected admission outcome.");
        Require(state.PendingCount == (repair ? 0 : 1), "The stopped-state check did not distinguish the variants.");
    }
    Console.WriteLine("Chapters 27 and 28: controlled stale admission detected, commit-time check preserved stop.");
}

static void CheckDestinationProtocol()
{
    var destination = new Destination();
    Require(destination.Apply("tenant-a:10", fencingToken: 1, amount: 7), "The initial write was declined.");
    Require(!destination.Apply("tenant-a:10", fencingToken: 1, amount: 7), "Redelivery reapplied the effect.");
    Require(destination.Apply("tenant-a:11", fencingToken: 2, amount: 9), "Replacement owner was rejected.");
    Require(!destination.Apply("tenant-a:12", fencingToken: 1, amount: 8), "Stale owner was allowed to write.");
    Require(destination.Total == 16, "Unexpected effects after redelivery and fencing.");
    Console.WriteLine("Chapter 33: in-memory destination applied unique effects and rejected a stale token.");
}

static void Require(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

sealed class Admission
{
    private readonly object _gate = new();
    private readonly List<int> _pending = [];
    private bool _open = true;

    public bool IsOpen()
    {
        lock (_gate)
            return _open;
    }

    public bool Commit(int id, bool requireOpenAtCommit)
    {
        lock (_gate)
        {
            if (requireOpenAtCommit && !_open)
                return false;
            // The deliberately broken branch uses the submitter's obsolete check.
            _pending.Add(id);
            return true;
        }
    }

    public int[] StopAndDrain()
    {
        lock (_gate)
        {
            _open = false;
            int[] drained = _pending.ToArray();
            _pending.Clear();
            return drained;
        }
    }

    public int PendingCount
    {
        get
        {
            lock (_gate)
                return _pending.Count;
        }
    }
}

sealed class Destination
{
    private readonly HashSet<string> _processed = [];
    private long _latestToken;
    public int Total { get; private set; }

    // Model one serialized destination transaction. Persistence is outside this fixture.
    public bool Apply(string key, long fencingToken, int amount)
    {
        if (fencingToken < _latestToken)
            return false;
        if (_processed.Contains(key))
        {
            _latestToken = fencingToken;
            return false;
        }
        int newTotal = checked(Total + amount);
        _processed.Add(key);
        _latestToken = fencingToken;
        Total = newTotal;
        return true;
    }
}
