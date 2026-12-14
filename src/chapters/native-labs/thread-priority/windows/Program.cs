using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Tracing;
using OsState = System.Diagnostics.ThreadState;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

if (args is ["sample"] && OperatingSystem.IsWindows())
    return Sample();
if (args is [ "decode", string path, string from, string to, .. string[] targets ] &&
    double.TryParse(from, out double start) && double.TryParse(to, out double end) &&
    start >= 0 && double.IsFinite(end) && end > start && targets.Length is >= 1 and <= 2 &&
    targets.All(t => int.TryParse(t, out int id) && id > 0))
    return Decode(path, start, end, targets.Select(int.Parse).ToHashSet());

Console.Error.WriteLine("Use sample (Windows) or decode TRACE.etl FROM_S TO_S TID [TID].");
return 2;

static int Sample()
{
    using var process = Process.GetCurrentProcess();
    nuint allowed = unchecked((nuint)(nint)process.ProcessorAffinity);
    if (BitOperations.PopCount((ulong)allowed) < 2)
        throw new InvalidOperationException("This lab needs two allowed logical CPUs in the process affinity mask.");

    int workerCpu = BitOperations.TrailingZeroCount((ulong)allowed);
    nuint workerMask = (nuint)1 << workerCpu;
    int observerCpu = BitOperations.TrailingZeroCount((ulong)(allowed & ~workerMask));
    nuint observerMask = (nuint)1 << observerCpu;
    using var lowStarted = new ManualResetEventSlim(false);
    using var highStarted = new ManualResetEventSlim(false);
    using var startLow = new ManualResetEvent(false);
    using var startHigh = new ManualResetEvent(false);
    using var finish = new ManualResetEvent(false);
    var clock = Stopwatch.StartNew();
    int lowTid = 0, highTid = 0;
    bool stopLow = false, stopHigh = false;
    Exception? lowError = null, highError = null;
    var timeout = TimeSpan.FromSeconds(8);

    Thread low = new(() =>
    {
        try
        {
            Pin(workerMask);
            lowTid = checked((int)NativeCalls.GetCurrentThreadId());
        }
        catch (Exception error) { lowError = error; }
        finally { lowStarted.Set(); }
        if (lowError is not null || !startLow.WaitOne(timeout)) return;
        // From here until the observer stops it, L performs CPU work only.
        long began = Stopwatch.GetTimestamp();
        while (!Volatile.Read(ref stopLow) && Stopwatch.GetElapsedTime(began) < timeout) { }
        finish.WaitOne(timeout);
    }) { Name = "priority-L", IsBackground = true, Priority = ThreadPriority.BelowNormal };

    Thread high = new(() =>
    {
        try
        {
            Pin(workerMask);
            highTid = checked((int)NativeCalls.GetCurrentThreadId());
        }
        catch (Exception error) { highError = error; }
        finally { highStarted.Set(); }
        if (highError is not null || !startHigh.WaitOne(timeout)) return;
        long began = Stopwatch.GetTimestamp();
        while (!Volatile.Read(ref stopHigh) && Stopwatch.GetElapsedTime(began) < timeout) { }
        finish.WaitOne(timeout);
    }) { Name = "priority-H", IsBackground = true, Priority = ThreadPriority.Highest };

    nuint oldMask = Pin(observerMask);
    bool lowLaunched = false, highLaunched = false;
    try
    {
        low.Start();
        lowLaunched = true;
        high.Start();
        highLaunched = true;
        if (!lowStarted.Wait(timeout) || !highStarted.Wait(timeout))
            throw new TimeoutException("The workers did not register.");
        if (lowError is not null || highError is not null)
            throw new AggregateException(new[] { lowError, highError }.OfType<Exception>());
        Console.WriteLine($"Native scheduler-state samples, PID={process.Id}, worker CPU={workerCpu}, observer CPU={observerCpu}");
        Console.WriteLine($"L native TID={lowTid}, BelowNormal; H native TID={highTid}, Highest");
        Observe("before wake", OsState.Running, OsState.Wait, openLow: true);
        Console.WriteLine($"{clock.Elapsed.TotalMilliseconds,8:F3} ms  observer opens H gate");
        startHigh.Set();
        Observe("H running", OsState.Ready, OsState.Running);
        Console.WriteLine($"{clock.Elapsed.TotalMilliseconds,8:F3} ms  observer asks H to park");
        Volatile.Write(ref stopHigh, true);
        Observe("after H parks", OsState.Running, OsState.Wait);
    }
    finally
    {
        Volatile.Write(ref stopHigh, true);
        Volatile.Write(ref stopLow, true);
        startLow.Set();
        startHigh.Set();
        finish.Set();
        bool highJoined = !highLaunched || high.Join(timeout);
        bool lowJoined = !lowLaunched || low.Join(timeout);
        Pin(oldMask);
        if (!highJoined || !lowJoined) throw new TimeoutException("A worker did not join.");
    }
    Console.WriteLine("Both workers joined.");
    return 0;

    void Observe(string phase, OsState stateL, OsState stateH, bool openLow = false)
    {
        if (openLow) startLow.Set();
        long began = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(began) < TimeSpan.FromSeconds(3))
        {
            process.Refresh();
            Reading? left = null, right = null;
            foreach (ProcessThread t in process.Threads)
            {
                using (t)
                {
                    if (t.Id == lowTid) left = new(t.ThreadState, t.BasePriority, t.CurrentPriority);
                    if (t.Id == highTid) right = new(t.ThreadState, t.BasePriority, t.CurrentPriority);
                }
            }
            if (left is { } l && right is { } h && l.State == stateL && h.State == stateH &&
                h.Current > l.Current)
            {
                Console.WriteLine($"{clock.Elapsed.TotalMilliseconds,8:F3} ms  {phase}: L {l.State} base/current={l.Base}/{l.Current}; H {h.State} base/current={h.Base}/{h.Current}");
                return;
            }
            Thread.Sleep(1);
        }
        throw new InvalidOperationException($"Missing scheduler-state sample for {phase}. No transition should be inferred from this run.");
    }
}

static nuint Pin(nuint mask)
{
    nuint previous = NativeCalls.SetThreadAffinityMask(NativeCalls.GetCurrentThread(), mask);
    if (previous == 0)
        throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError(), "SetThreadAffinityMask");
    return previous;
}

static int Decode(string path, double start, double end, HashSet<int> ids)
{
    using var trace = new ETWTraceEventSource(path);
    int count = 0;
    trace.Kernel.ThreadCSwitch += e =>
    {
        double time = e.TimeStampRelativeMSec / 1000;
        if (time < start || time > end || !(ids.Contains(e.OldThreadID) || ids.Contains(e.NewThreadID))) return;
        Console.WriteLine($"{time:F9} s cpu={e.ProcessorNumber} CSwitch " +
            $"old={e.OldThreadID} p={e.OldThreadPriority} state={e.OldThreadState} reason={e.OldThreadWaitReason} " +
            $"-> new={e.NewThreadID} p={e.NewThreadPriority}");
        count++;
    };
    trace.Kernel.DispatcherReadyThread += e =>
    {
        double time = e.TimeStampRelativeMSec / 1000;
        if (time < start || time > end || !ids.Contains(e.AwakenedThreadID)) return;
        Console.WriteLine($"{time:F9} s cpu={e.ProcessorNumber} ReadyThread target={e.AwakenedThreadID}");
        count++;
    };
    trace.Process();
    Console.WriteLine($"matching rows={count}; ETL reported events lost={trace.EventsLost}");
    return count > 0 && trace.EventsLost == 0 ? 0 : 1;
}

readonly record struct Reading(OsState State, int Base, int Current);
static class NativeCalls
{
    [DllImport("kernel32.dll", ExactSpelling = true)]
    internal static extern nint GetCurrentThread();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    internal static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern nuint SetThreadAffinityMask(nint thread, nuint mask);
}
