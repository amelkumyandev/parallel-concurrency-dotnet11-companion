using System.Diagnostics;
using System.Diagnostics.Tracing;

[EventSource(Name = "Book-Runtime-Internals")]
internal sealed class LabTrace : EventSource
{
    public static readonly LabTrace Log = new();

    private LabTrace() { }

    [Event(1, Level = EventLevel.Informational)]
    public void Step(string name) => WriteEvent(1, name);

    [Event(2, Level = EventLevel.Informational)]
    public void DependsOn(string waiting, string required) => WriteEvent(2, waiting, required);

    [NonEvent]
    public void WaitForCollector(TimeSpan timeout)
    {
        var elapsed = Stopwatch.StartNew();
        while (!IsEnabled() && elapsed.Elapsed < timeout)
            Thread.Sleep(20);
        if (!IsEnabled())
            throw new TimeoutException("Start dotnet-trace with the Book-Runtime-Internals provider enabled.");
    }
}
