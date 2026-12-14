using System.Globalization;

bool quickStart = args is ["--quickstart"] or ["--quickstart", "--ack-b-first"];
bool acknowledgeBFirst = args is ["--quickstart", "--ack-b-first"];
if (args.Length > 0 && !quickStart)
{
    Console.Error.WriteLine("Use --quickstart, optionally followed by --ack-b-first.");
    return 2;
}

await RunScenarioAsync(allowOverlap: false, quickStart, acknowledgeBFirst: false);
Console.WriteLine();
await RunScenarioAsync(allowOverlap: true, quickStart, acknowledgeBFirst);
return 0;

static async Task RunScenarioAsync(bool allowOverlap, bool quickStart, bool acknowledgeBFirst)
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    CancellationToken cancellationToken = deadline.Token;
    var first = new TelemetryEvent("A", "21");
    var second = new TelemetryEvent("B", "34");
    var timeline = new Timeline();
    var sink = new GatedSink(timeline, first.Id, second.Id);

    timeline.Record(first.Id, Stage.Offered);
    timeline.Record(second.Id, Stage.Offered);

    Task firstProcessing = ProcessEventAsync(first, sink, timeline, cancellationToken);
    Task secondProcessing = allowOverlap
        ? ProcessEventAsync(second, sink, timeline, cancellationToken)
        : ProcessAfterAsync(firstProcessing, second, sink, timeline, cancellationToken);
    Task sinkDriver = CompleteWritesAsync(
        allowOverlap, acknowledgeBFirst, first.Id, second.Id,
        firstProcessing, secondProcessing, sink, cancellationToken);

    await Task.WhenAll(firstProcessing, secondProcessing, sinkDriver);

    TraceEntry[] entries = timeline.Snapshot();
    VerifyTimeline(entries, first, second, allowOverlap, acknowledgeBFirst);

    Console.WriteLine(allowOverlap ? "Overlapping acknowledgment waits" : "Serial processing");
    foreach (TraceEntry entry in entries)
    {
        if (quickStart && entry.Stage != Stage.Acknowledged &&
            (entry.EventId != second.Id || entry.Stage != (allowOverlap ? Stage.SinkRequested : Stage.Accepted)))
            continue;

        string reading = entry.Reading is int value
            ? $" reading={value.ToString(CultureInfo.InvariantCulture)}"
            : "";
        Console.WriteLine($"{entry.Position,2}  {entry.EventId}  {entry.Stage}{reading}");
    }
    Console.WriteLine("Timeline assertions passed.");
}

static async Task ProcessAfterAsync(
    Task previous, TelemetryEvent telemetry, GatedSink sink,
    Timeline timeline, CancellationToken cancellationToken)
{
    await previous;
    await ProcessEventAsync(telemetry, sink, timeline, cancellationToken);
}

static async Task ProcessEventAsync(
    TelemetryEvent telemetry, GatedSink sink, Timeline timeline,
    CancellationToken cancellationToken)
{
    timeline.Record(telemetry.Id, Stage.Accepted);
    timeline.Record(telemetry.Id, Stage.ParseStarted);
    int reading = int.Parse(telemetry.Payload, CultureInfo.InvariantCulture);
    timeline.Record(telemetry.Id, Stage.ParseCompleted);

    await sink.WriteAsync(telemetry.Id, reading, cancellationToken);
    timeline.Record(telemetry.Id, Stage.Acknowledged);
}

static async Task CompleteWritesAsync(
    bool allowOverlap, bool acknowledgeBFirst, string firstId, string secondId,
    Task firstProcessing, Task secondProcessing,
    GatedSink sink, CancellationToken cancellationToken)
{
    await sink.WaitForRequestAsync(firstId, cancellationToken);

    if (allowOverlap)
        await sink.WaitForRequestAsync(secondId, cancellationToken);

    if (acknowledgeBFirst)
    {
        sink.ReleaseAcknowledgment(secondId);
        await secondProcessing;
        sink.ReleaseAcknowledgment(firstId);
        return;
    }

    sink.ReleaseAcknowledgment(firstId);
    await firstProcessing;
    await sink.WaitForRequestAsync(secondId, cancellationToken);
    sink.ReleaseAcknowledgment(secondId);
}

static void VerifyTimeline(
    TraceEntry[] entries, TelemetryEvent first, TelemetryEvent second,
    bool allowOverlap, bool acknowledgeBFirst)
{
    Stage[] expected = Enum.GetValues<Stage>();
    foreach (TelemetryEvent telemetry in new[] { first, second })
    {
        TraceEntry[] eventEntries = entries.Where(entry => entry.EventId == telemetry.Id).ToArray();
        if (!eventEntries.Select(entry => entry.Stage).SequenceEqual(expected))
            throw new InvalidOperationException($"Invalid transitions for event {telemetry.Id}.");

        TraceEntry request = eventEntries.Single(entry => entry.Stage == Stage.SinkRequested);
        if (request.Reading != int.Parse(telemetry.Payload, CultureInfo.InvariantCulture))
            throw new InvalidOperationException($"Incorrect reading for event {telemetry.Id}.");
    }

    int firstAcknowledgment = PositionOf(first.Id, Stage.Acknowledged);
    int secondAdmission = PositionOf(second.Id, Stage.Accepted);
    int secondRequest = PositionOf(second.Id, Stage.SinkRequested);

    bool expectedOrder = allowOverlap
        ? secondRequest < firstAcknowledgment
        : firstAcknowledgment < secondAdmission;

    if (!expectedOrder)
        throw new InvalidOperationException("The fixture did not produce the intended schedule.");

    if ((PositionOf(second.Id, Stage.Acknowledged) < firstAcknowledgment) != acknowledgeBFirst)
        throw new InvalidOperationException("The acknowledgment order did not match the selected policy.");

    int PositionOf(string eventId, Stage stage) =>
        entries.Single(entry => entry.EventId == eventId && entry.Stage == stage).Position;
}

enum Stage
{
    Offered,
    Accepted,
    ParseStarted,
    ParseCompleted,
    SinkRequested,
    Acknowledged,
}

sealed record TelemetryEvent(string Id, string Payload);

sealed record TraceEntry(int Position, string EventId, Stage Stage, int? Reading);

sealed class Timeline
{
    private readonly List<TraceEntry> _entries = [];

    public void Record(string eventId, Stage stage, int? reading = null)
    {
        lock (_entries)
        {
            _entries.Add(new TraceEntry(_entries.Count + 1, eventId, stage, reading));
        }
    }

    public TraceEntry[] Snapshot()
    {
        lock (_entries)
        {
            return _entries.ToArray();
        }
    }
}

sealed class GatedSink(Timeline timeline, params string[] eventIds)
{
    private readonly Dictionary<string, PendingWrite> _writes =
        eventIds.ToDictionary(id => id, _ => new PendingWrite());

    public Task WriteAsync(string eventId, int reading, CancellationToken cancellationToken)
    {
        PendingWrite write = _writes[eventId];
        timeline.Record(eventId, Stage.SinkRequested, reading);
        write.Requested.SetResult();
        return write.Acknowledgment.Task.WaitAsync(cancellationToken);
    }

    public Task WaitForRequestAsync(string eventId, CancellationToken cancellationToken) =>
        _writes[eventId].Requested.Task.WaitAsync(cancellationToken);

    public void ReleaseAcknowledgment(string eventId) =>
        _writes[eventId].Acknowledgment.SetResult();

    private sealed class PendingWrite
    {
        public TaskCompletionSource Requested { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Acknowledgment { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
