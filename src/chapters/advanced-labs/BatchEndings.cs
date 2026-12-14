using System.Threading.Channels;

internal static partial class Labs
{
    // One reader. Empty and untimed means the input completed cleanly.
    private static async Task<(float[] Values, bool Timed)> MakeBatchAsync(
        ChannelReader<float> input, CancellationToken stop)
    {
        if (!await input.WaitToReadAsync(stop)) return ([], false);
        var batch = new List<float>(3) { await input.ReadAsync(stop) };
        using var age = CancellationTokenSource.CreateLinkedTokenSource(stop);
        age.CancelAfter(TimeSpan.FromMilliseconds(40));
        try
        {
            while (batch.Count < 3 && await input.WaitToReadAsync(age.Token))
                batch.Add(await input.ReadAsync(age.Token));
        }
        catch (OperationCanceledException ex) when (
            ex.CancellationToken == age.Token && age.IsCancellationRequested)
        {
            stop.ThrowIfCancellationRequested();
            return (batch.ToArray(), true);
        }
        return (batch.ToArray(), false);
    }

    private static async Task CheckBatchEndingsAsync(CancellationToken stop)
    {
        var input = Channel.CreateUnbounded<float>();
        input.Writer.TryWrite(5);
        input.Writer.TryWrite(7);
        input.Writer.Complete();
        var final = MakeBatchAsync(input.Reader, stop);
        Check(await final is ([5, 7], false), "Clean close lost the short batch.");
        Check(await MakeBatchAsync(input.Reader, stop) is ([], false), "Missing end marker.");

        var broken = Channel.CreateUnbounded<float>();
        broken.Writer.TryWrite(8);
        var fault = new IOException("source failed");
        broken.Writer.Complete(fault);
        try
        {
            await MakeBatchAsync(broken.Reader, stop);
            throw new InvalidOperationException("Upstream failure became clean completion.");
        }
        catch (IOException ex) when (ReferenceEquals(ex, fault)) { }

        var idle = Channel.CreateUnbounded<float>();
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(stop);
        idle.Writer.TryWrite(9);
        var pending = MakeBatchAsync(idle.Reader, caller.Token);
        caller.Cancel();
        try
        {
            await pending;
            throw new InvalidOperationException("Caller cancellation became a timed batch.");
        }
        catch (OperationCanceledException ex) when (ex.CancellationToken == caller.Token) { }
        finally { idle.Writer.TryComplete(); }
        Console.WriteLine("  batch endings: clean [5,7], then empty; fault and caller cancellation propagated");
    }
}
