using System.Collections.Concurrent;
using System.Threading.Channels;

if (args is ["--capacity", string outputDirectory])
{
    await TelemetryLoad.CompareCapacityAsync(outputDirectory);
    return;
}

if (args is ["--load"])
{
    await TelemetryLoad.RunAsync();
    return;
}

if (args.Length != 0)
    throw new ArgumentException("Use --load, --capacity <new-output-directory>, or no arguments.");

using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(15));
CancellationToken stop = watchdog.Token;
await RunTelemetryAsync(stop);
await CompareEventPathsAsync(stop);

static async Task RunTelemetryAsync(CancellationToken stop)
{
    var intake = Channel.CreateBounded<Sample>(new BoundedChannelOptions(2)
    {
        SingleWriter = true,
        FullMode = BoundedChannelFullMode.Wait
    });
    var accepted = new List<int>();
    var rejected = new List<int>();
    var outcomes = new ConcurrentDictionary<int, string>();
    foreach (var sample in new[] { new Sample(1, 10), new Sample(2, 20), new Sample(3, 30) })
    {
        (intake.Writer.TryWrite(sample) ? accepted : rejected).Add(sample.Id);
    }

    async Task ConsumeAsync()
    {
        await foreach (Sample first in intake.Reader.ReadAllAsync(stop))
        {
            Apply(first);
            if (intake.Reader.TryRead(out Sample second))
                Apply(second);
        }
    }

    void Apply(Sample sample)
    {
        string outcome;
        try
        {
            outcome = $"stored:{WriteToSink(sample)}";
        }
        catch (SampleSinkException)
        {
            outcome = "failed";
        }
        Require(outcomes.TryAdd(sample.Id, outcome), "Accepted sample completed twice.");
    }

    Task workers = Task.WhenAll(ConsumeAsync(), ConsumeAsync());
    try
    {
        foreach (var sample in new[] { new Sample(4, 40), new Sample(5, 50) })
        {
            await intake.Writer.WriteAsync(sample, stop);
            accepted.Add(sample.Id);
        }
    }
    finally
    {
        intake.Writer.TryComplete();
        await workers.WaitAsync(stop);
    }

    Require(accepted.SequenceEqual(new[] { 1, 2, 4, 5 }) && rejected.SequenceEqual(new[] { 3 }) &&
        outcomes.Keys.Order().SequenceEqual(accepted) && outcomes[2] == "failed" &&
        outcomes[1] == "stored:20" && outcomes[4] == "stored:80" && outcomes[5] == "stored:100",
        "Terminal outcomes do not reconcile with admission.");
    Console.WriteLine("Telemetry: offered 5, accepted 4, rejected 1, stored 3, failed 1.");
}

static int WriteToSink(Sample sample) => sample.Id == 2
    ? throw new SampleSinkException()
    : checked(sample.Reading * 2);

static async Task CompareEventPathsAsync(CancellationToken stop)
{
    const int capacity = 4;
    var ring = new SpscRing(capacity, long.MaxValue - 2);
    var channel = Channel.CreateBounded<int>(new BoundedChannelOptions(capacity)
    {
        SingleReader = true,
        SingleWriter = true,
        FullMode = BoundedChannelFullMode.Wait
    });
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var ringValues = new List<int>();
    var channelValues = new List<int>();
    Task readRing = Task.Run(async () =>
    {
        await release.Task.WaitAsync(stop);
        while (ring.TryRead(out int value))
            ringValues.Add(value);
    }, stop);
    Task readChannel = Task.Run(async () =>
    {
        await release.Task.WaitAsync(stop);
        await foreach (int value in channel.Reader.ReadAllAsync(stop))
            channelValues.Add(value);
    }, stop);

    int declines = 0;
    try
    {
        for (int sequence = 0; sequence < 6; sequence++)
        {
            bool ringAccepted = ring.TryWrite(sequence);
            bool channelAccepted = channel.Writer.TryWrite(sequence);
            Require(ringAccepted == channelAccepted, "Policies diverged under the same consumer gate.");
            if (!ringAccepted)
                declines++;
        }
    }
    finally
    {
        channel.Writer.TryComplete();
        release.TrySetResult();
        await Task.WhenAll(readRing, readChannel).WaitAsync(stop);
    }
    Require(declines == 2 && ringValues.SequenceEqual(new[] { 0, 1, 2, 3 }) &&
        ringValues.SequenceEqual(channelValues), "The matching bounded paths lost FIFO or rollover.");
    Console.WriteLine("Event paths: ring and channel accepted 0,1,2,3 and rejected 4,5 at capacity.");
}

static void Require(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

readonly record struct Sample(int Id, int Reading);
sealed class SampleSinkException : Exception;
