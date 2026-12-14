# Chapter 4 thread priority labs

Both experiments put L and H on the same logical CPU and use a separate controller CPU. L starts doing CPU work while H waits. The controller opens H's gate and H eventually parks on a second gate. Thread IDs and timings vary on repeat runs.

## Windows

Use PowerShell from the extracted companion root, with two CPUs allowed to the process and a .NET SDK that can target .NET 10.

~~~
$lab = 'src/chapters/native-labs/thread-priority'
$project = "$lab/windows/WindowsPriority.csproj"
dotnet run --project $project -c Release -- sample
~~~

Compare with [the actual regular-user run](windows-samples.txt), captured using .NET SDK 10.0.401. The snapshots show both threads' states at three observation times. They have no kernel event timestamps. If a required pair of states is missing, the program reports it. A quieter system may make the handoff easier to observe.

Follow the pinned download in [the Windows ETW lab](../windows-etw/README.md). Keep the checked ETL path in $sample. The ETL SHA-256 is 0B3BFAC0089A8D6A8D4C66BB7496088C23808DFB0FD26A429D1A330175D29969.

~~~
dotnet run --project $project -c Release -- decode $sample 2.60813 2.63561 10364
dotnet run --project $project -c Release -- decode $sample 2.634778 2.634796 10364 4536
~~~

Read [the kernel rows](windows-etw.txt) and [the practice output](windows-etw-practice.txt). In the practice window, 4536 is preempted on CPU1 at 2.634790130 s and next runs on CPU2 at 2.634795261 s. Its switch-out state is Ready. The reason code 32 is WrPreempted. The decoder uses TraceEvent 4.0.2 and prints the ETL's reported loss count. [CSwitch schema](https://learn.microsoft.com/en-us/windows/win32/etw/cswitch).

To capture your own ETL, use the recording procedure in the Chapter 4 Windows scheduler lab on a Windows development machine with kernel-profiling access. Run the sample command during the recording, then supply that ETL and the two native TIDs printed by the sample to the priority decoder. Start with a wide time window in seconds since recording began. In WPA, use CPU Usage (Precise) and search by native TID and switch time. WPR on the verification console reported 0xc5585011, so the events shipped here are the independent Visual Studio replay. [WPR command reference](https://learn.microsoft.com/en-us/windows-hardware/test/wpt/wpr-command-line-options).

## Linux

Use Linux with tracefs mounted, two allowed logical CPUs, a C compiler and Python 3. Start under SCHED_OTHER with nice 0. Use privileges authorized for tracefs. The script creates a private tracing instance and cleans it up at exit. The recorded run used Linux 6.6.114.1-microsoft-standard-WSL2 and GCC 13.3.0.

~~~sh
lab=src/chapters/native-labs/thread-priority
out=$(mktemp -d)
cc -std=c11 -O2 -Wall -Wextra -Werror -pthread \
  "$lab/priority-linux.c" -o "$out/priority-linux"
sudo sh "$lab/capture-priority-linux.sh" \
  "$out/priority.trace" "$out/priority-linux"
sudo cat "$out/priority.trace" | python3 "$lab/read-priority-trace.py" -
~~~

Decode the saved trace without elevated access.

~~~sh
python3 "$lab/read-priority-trace.py" \
  evidence/native-labs/thread-priority/linux-raw.trace
~~~

Compare [workload output](linux-workload.txt), [raw trace](linux-raw.trace), and [decoded output](linux-decoded.txt). The filtered buffer reports all 149 entries retained. Its timestamps use the mono clock. S means interruptible sleep. R means runnable at switch-out. R+ adds the explicit kernel preemption marker. Here the direct handoff shows R, and L's loop neither blocks nor yields at that point. Nice affects relative scheduling weight. The trace alone cannot establish which scheduler condition triggered the switch. [Linux scheduler tracepoint states](https://github.com/torvalds/linux/blob/v6.6/include/trace/events/sched.h).

For practice, follow trace TID 6358. H wakes at 150714.248083 s and runs at 150714.248086 s. H leaves CPU0 in R at 150714.252010 s and returns at 150714.256009 s without an intervening H wakeup. H later leaves in S after the park marker and sleeps on its finish gate.
