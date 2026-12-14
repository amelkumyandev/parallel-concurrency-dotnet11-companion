using System.Buffers;
using System.Numerics;
using System.Threading.Channels;

using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(15));
CancellationToken stop = watchdog.Token;
RunAnalytics(stop);
await RunInferenceAsync(stop);

static void RunAnalytics(CancellationToken stop)
{
    int[] input = Enumerable.Range(0, 10_003).Select(i => i % 19).ToArray();
    const int width = 1_024;
    int blocks = (input.Length + width - 1) / width;
    long[] partials = new long[blocks];
    Parallel.For(0, blocks, new ParallelOptions { CancellationToken = stop, MaxDegreeOfParallelism = 3 }, block =>
    {
        int start = block * width;
        int length = Math.Min(width, input.Length - start);
        partials[block] = SumSmallValues(input.AsSpan(start, length), stop);
    });

    long expected = input.Aggregate(0L, (accumulator, value) => accumulator + value);
    long observed = partials.Sum();
    Require(expected == observed && blocks == 10, "Parallel reduction did not match the sequential reference.");
    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    try
    {
        Parallel.For(0, blocks, new ParallelOptions { CancellationToken = cancelled.Token },
            _ => throw new InvalidOperationException("A pre-cancelled loop ran a body."));
        throw new InvalidOperationException("Expected cancellation.");
    }
    catch (OperationCanceledException error) when (error.CancellationToken == cancelled.Token)
    {
    }
    Console.WriteLine($"Analytics: {input.Length} values, {blocks} blocks, sum {observed}; cancelled loop ran no body.");
}

static long SumSmallValues(ReadOnlySpan<int> span, CancellationToken stop)
{
    // This kernel has a fixed block width and inputs in [0,18]. Lane sums fit in Int32.
    int i = 0;
    var accumulator = Vector<int>.Zero;
    for (; i <= span.Length - Vector<int>.Count; i += Vector<int>.Count)
    {
        if (i % 256 == 0)
            stop.ThrowIfCancellationRequested();
        accumulator += new Vector<int>(span.Slice(i));
    }
    long sum = Vector.Sum(accumulator);
    for (; i < span.Length; i++)
        sum += span[i];
    return sum;
}

static async Task RunInferenceAsync(CancellationToken stop)
{
    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    DateTimeOffset now = DateTimeOffset.UnixEpoch.AddSeconds(3);
    Request[] requests =
    [
        new(1, 1f, now.AddSeconds(5), stop),
        new(2, 2f, now.AddSeconds(5), stop),
        new(3, 3f, now.AddSeconds(-1), stop),
        new(4, 4f, now.AddSeconds(5), cancelled.Token),
        new(5, 5f, now.AddSeconds(5), stop),
        new(6, 6f, now.AddSeconds(5), stop)
    ];
    var batchSizes = new List<int>();
    await RunScorerAsync(requests, new LocalScorer(), () => now, batchSizes, stop);
    Outcome[] results = await Task.WhenAll(requests.Select(request => request.Result.Task)).WaitAsync(stop);
    Require(batchSizes.SequenceEqual(new[] { 3, 1 }), "The bounded worker used the wrong batch sizes.");
    foreach (int index in new[] { 0, 1, 4, 5 })
    {
        float expected = 1.5f * requests[index].Feature + 0.25f;
        Require(results[index].Status == "scored" && Math.Abs(results[index].Value - expected) < 1e-6,
            "Batched score did not match the sequential oracle.");
    }
    Require(results[2].Status == "expired" && results[3].Status == "cancelled",
        "Expired/cancelled inputs must reach terminal states without using the provider.");
    Console.WriteLine("Inference: batches 3,1; 4 scores match scalar oracle; 1 expired, 1 cancelled.");

    Request[] providerFailure = [new(7, 1f, now.AddSeconds(5), stop), new(8, 2f, now.AddSeconds(5), stop)];
    try
    {
        await RunScorerAsync(providerFailure, new LocalScorer(fail: true), () => now, [], stop);
        throw new InvalidOperationException("Expected a provider failure.");
    }
    catch (ProviderException)
    {
        Require(providerFailure.All(x => x.Result.Task.IsCompletedSuccessfully &&
            x.Result.Task.Result.Status == "provider-failed"), "Provider failure stranded accepted inputs.");
    }
    Console.WriteLine("Inference provider fault: both accepted requests reached a failed disposition.");
}

static async Task RunScorerAsync(Request[] requests, LocalScorer provider, Func<DateTimeOffset> timestamp,
    List<int> batchSizes, CancellationToken stop)
{
    var intake = Channel.CreateBounded<Request>(new BoundedChannelOptions(6)
    {
        SingleWriter = true, SingleReader = true, FullMode = BoundedChannelFullMode.Wait
    });
    // This replay admits a bounded input set before running the single reader.
    foreach (Request request in requests)
        Require(intake.Writer.TryWrite(request), "The controlled input set exceeds the fixture capacity.");
    intake.Writer.Complete();
    try
    {
        await ScoreBatchesAsync(intake.Reader, provider, timestamp, batchSizes, stop);
    }
    catch (Exception error) when (error is ProviderException or OperationCanceledException)
    {
        string status = error is ProviderException ? "provider-failed" : "aborted";
        foreach (Request request in requests)
            request.Result.TrySetResult(new Outcome(status, 0));
        throw;
    }
}

static async Task ScoreBatchesAsync(ChannelReader<Request> reader, LocalScorer provider,
    Func<DateTimeOffset> timestamp, List<int> batchSizes, CancellationToken stop)
{
    const int maxBatch = 3;
    var members = new Request[maxBatch];
    using IMemoryOwner<float> inputs = MemoryPool<float>.Shared.Rent(maxBatch);
    using IMemoryOwner<float> outputs = MemoryPool<float>.Shared.Rent(maxBatch);
    while (await reader.WaitToReadAsync(stop))
    {
        int count = 0;
        while (count < members.Length && reader.TryRead(out Request? request))
        {
            string? reason = Unserviceable(request, timestamp());
            if (reason is not null)
            {
                request.Result.SetResult(new Outcome(reason, 0));
                continue;
            }
            members[count] = request;
            inputs.Memory.Span[count++] = request.Feature;
        }
        if (count == 0)
            continue;
        batchSizes.Add(count);
        provider.Score(inputs.Memory.Span[..count], outputs.Memory.Span[..count]);
        for (int i = 0; i < count; i++)
        {
            Request request = members[i];
            string? reason = Unserviceable(request, timestamp());
            request.Result.SetResult(reason is null
                ? new Outcome("scored", outputs.Memory.Span[i])
                : new Outcome(reason, 0));
            members[i] = null!;
        }
    }
}

static string? Unserviceable(Request request, DateTimeOffset now)
{
    if (request.Cancellation.IsCancellationRequested)
        return "cancelled";
    return now >= request.Deadline ? "expired" : null;
}

static void Require(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

sealed record Request(int Id, float Feature, DateTimeOffset Deadline, CancellationToken Cancellation)
{
    public TaskCompletionSource<Outcome> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

readonly record struct Outcome(string Status, float Value);

sealed class LocalScorer(bool fail = false)
{
    public void Score(ReadOnlySpan<float> features, Span<float> scores)
    {
        if (fail)
            throw new ProviderException();
        for (int i = 0; i < features.Length; i++)
            scores[i] = 1.5f * features[i] + 0.25f;
    }
}

sealed class ProviderException : Exception;
