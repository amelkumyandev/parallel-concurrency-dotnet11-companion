using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Tracing;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

if (args is ["workload"] && OperatingSystem.IsWindows())
{
    RunWorker();
    return 0;
}

if (args is ["decode", string path, string tid, string from, string to] &&
    int.TryParse(tid, out int threadId) && threadId > 0 &&
    double.TryParse(from, out double start) && start >= 0 &&
    double.TryParse(to, out double end) && double.IsFinite(end) && end > start)
{
    return Decode(path, threadId, start, end);
}

Console.Error.WriteLine("Use workload (Windows) or decode TRACE.etl NATIVE_TID FROM_S TO_S");
return 2;

static void RunWorker()
{
    using var gate = new ManualResetEvent(false);
    using var published = new ManualResetEventSlim(false);
    using var process = Process.GetCurrentProcess();
    int nativeId = 0;
    bool resumed = false;
    var worker = new Thread(() =>
    {
        nativeId = checked((int)GetCurrentThreadId());
        published.Set();
        resumed = gate.WaitOne(TimeSpan.FromSeconds(15));
    });

    worker.Start();
    try
    {
        if (!published.Wait(TimeSpan.FromSeconds(5)) ||
            !SpinWait.SpinUntil(() => IsWaiting(process, nativeId), TimeSpan.FromSeconds(5)))
        {
            throw new TimeoutException("The worker did not enter the gate wait.");
        }

        Console.WriteLine($"pid={process.Id} workerManaged={worker.ManagedThreadId} workerTid={nativeId} releaseTid={GetCurrentThreadId()}");
        Console.WriteLine("Observed worker in Windows Wait state; holding the gate closed for 250 ms.");
        Thread.Sleep(250);
        Console.WriteLine("Releasing the gate.");
    }
    finally
    {
        gate.Set();
        worker.Join();
    }

    if (!resumed)
        throw new TimeoutException("The worker's gate wait expired.");

    Console.WriteLine("Worker resumed and joined.");
}

static bool IsWaiting(Process process, int threadId)
{
    process.Refresh();
    foreach (ProcessThread thread in process.Threads)
    {
        using (thread)
        {
            if (thread.Id == threadId)
                return thread.ThreadState == System.Diagnostics.ThreadState.Wait;
        }
    }

    return false;
}

static int Decode(string path, int threadId, double start, double end)
{
    using var trace = new ETWTraceEventSource(path);
    var rows = new List<(double Seconds, string Detail)>();

    trace.Kernel.DispatcherReadyThread += e =>
    {
        var seconds = e.TimeStampRelativeMSec / 1000;
        if (e.AwakenedThreadID == threadId && seconds >= start && seconds <= end)
            rows.Add((seconds, $"ReadyThread target={e.AwakenedThreadID} cpu={e.ProcessorNumber}"));
    };
    trace.Kernel.ThreadCSwitch += e =>
    {
        var seconds = e.TimeStampRelativeMSec / 1000;
        if (seconds < start || seconds > end)
            return;

        if (e.OldThreadID == threadId)
            rows.Add((seconds, $"CSwitch old={e.OldThreadID} state={e.OldThreadState} cpu={e.ProcessorNumber}"));
        if (e.NewThreadID == threadId)
            rows.Add((seconds, $"CSwitch new={e.NewThreadID} cpu={e.ProcessorNumber}"));
    };
    trace.Process();

    foreach (var row in rows.OrderBy(row => row.Seconds))
        Console.WriteLine($"{row.Seconds:F9} s  {row.Detail}");
    Console.WriteLine($"matching event rows={rows.Count}; ETL reported events lost={trace.EventsLost}");
    return rows.Count > 0 && trace.EventsLost == 0 ? 0 : 1;
}

[DllImport("kernel32.dll", ExactSpelling = true)]
static extern uint GetCurrentThreadId();
