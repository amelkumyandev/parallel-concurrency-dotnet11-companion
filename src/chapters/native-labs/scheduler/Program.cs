using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

if (!OperatingSystem.IsLinux() || args is not [string instance])
{
    Console.Error.WriteLine("Use SchedulerWorker on Linux with the private tracefs instance path.");
    return 2;
}

using var registered = new ManualResetEventSlim();
using var start = new ManualResetEvent(false);
using var release = new ManualResetEvent(false);
using var marker = new StreamWriter(
    new FileStream(Path.Combine(instance, "trace_marker"), FileMode.Open, FileAccess.Write, FileShare.ReadWrite),
    new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
{
    AutoFlush = true
};
int workerTid = 0, workerManagedId = 0;
int parking = 0;
Exception? workerError = null;
var timeout = TimeSpan.FromSeconds(10);

void WriteControl(string file, string value) => File.WriteAllText(Path.Combine(instance, file), value + "\n");
void Mark(string phase)
{
    lock (marker)
        marker.WriteLine($"book_scheduler {phase} tid={workerTid}");
}

var worker = new Thread(() =>
{
    try
    {
        workerTid = Linux.GetTid();
        workerManagedId = Environment.CurrentManagedThreadId;
        Mark("identity");
        registered.Set();
        if (!start.WaitOne(timeout)) throw new TimeoutException("The controller did not arm tracing.");
        Mark("park-request");
        Volatile.Write(ref parking, 1);
        if (!release.WaitOne(timeout)) throw new TimeoutException("The controller did not release the worker.");
        Mark("worker-resumed");
    }
    catch (Exception error) { workerError = error; }
}) { IsBackground = true, Name = "book-waiter" };

WriteControl("tracing_on", "1");
worker.Start();
try
{
    if (!registered.Wait(timeout)) throw new TimeoutException("The worker did not register.");
    // Trace headers and filter fields may use the initial PID namespace.
    // Read the kernel TID off a marker written by this precise worker.
    string trace = File.ReadAllText(Path.Combine(instance, "trace"));
    Match identity = Regex.Match(trace,
        $@"^.*?-(\d+)\s+\[\d+\].*:\s+tracing_mark_write:\s+book_scheduler identity tid={workerTid}\s*$",
        RegexOptions.Multiline);
    if (!identity.Success) throw new InvalidOperationException("The worker identity marker is missing.");
    int kernelTid = int.Parse(identity.Groups[1].Value);
    WriteControl("events/sched/sched_wakeup/filter", $"pid == {kernelTid}");
    WriteControl("events/sched/sched_switch/filter", $"prev_pid == {kernelTid} || next_pid == {kernelTid}");
    WriteControl("events/sched/sched_wakeup/enable", "1");
    WriteControl("events/sched/sched_switch/enable", "1");
    start.Set();

    // State S is checked only after the worker announces the test wait. The
    // trace reader independently requires an S switch-out before release.
    string statusPath = $"/proc/self/task/{workerTid}/stat";
    long before = System.Diagnostics.Stopwatch.GetTimestamp();
    while (Volatile.Read(ref parking) == 0 || !Sleeping(statusPath))
    {
        if (System.Diagnostics.Stopwatch.GetElapsedTime(before) >= timeout)
            throw new TimeoutException("The worker did not park in the test wait.");
        Thread.Sleep(1);
    }
    Mark("application-release");
    release.Set();
    if (!worker.Join(timeout)) throw new TimeoutException("The worker did not finish.");
    if (workerError is not null) throw workerError;
    Console.WriteLine($"worker managed_id={workerManagedId}, process-visible tid={workerTid}, trace tid={kernelTid}; waker visible tid={Linux.GetTid()}");
}
finally
{
    start.Set();
    release.Set();
    worker.Join(timeout);
    WriteControl("tracing_on", "0");
}
return 0;

static bool Sleeping(string path)
{
    string record = File.ReadAllText(path);
    int endOfName = record.LastIndexOf(')');
    return endOfName >= 0 && record.Length > endOfName + 2 && record[endOfName + 2] == 'S';
}

internal static class Linux
{
    [DllImport("libc", EntryPoint = "gettid")]
    internal static extern int GetTid();
}
