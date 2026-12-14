# Chapter 4 Windows scheduler lab

## Replay a recorded wait

Use Windows and a .NET 11 SDK. Windows Performance Analyzer (WPA) is part of the Windows Performance Toolkit. An existing ETL can be opened and decoded without starting a privileged recording. Start from the extracted companion root. The trace is Bruce Dawson's public Visual Studio wait-analysis example. It is available from its original source. [Original walkthrough](https://randomascii.wordpress.com/2012/05/05/xperf-wait-analysisfinding-idle-time/). [WPA setup](https://learn.microsoft.com/en-us/windows-hardware/test/wpt/windows-performance-analyzer).

```powershell
$asset = '2015-09-25_20-56-25 VS F8 short hang'
$rev = 'cfd689d627aee0b9b75a3447eae20443f1ace30d'
$base = "https://raw.githubusercontent.com/randomascii/bigfiles/$rev/ETWTraces"
$url = "$base/$([uri]::EscapeDataString($asset)).zip"
$work = Join-Path $env:TEMP ('book-etw-replay-' + [guid]::NewGuid())
New-Item -ItemType Directory $work | Out-Null
$zip = Join-Path $work 'sample.zip'
Invoke-WebRequest $url -OutFile $zip
$expected = '90AF557DDBBB9BAED712E5A83FFA283C1146C54F21EBC4863771A6298AB06A79'
if ((Get-FileHash $zip).Hash -ne $expected) { throw 'Unexpected sample ZIP hash.' }
Expand-Archive $zip $work
$sample = Join-Path $work "$asset.etl"
```

The ETL's SHA-256 is `0B3BFAC0089A8D6A8D4C66BB7496088C23808DFB0FD26A429D1A330175D29969`. Keep the trace file path in `$sample` for the following commands.

```powershell
$project = 'src/chapters/native-labs/windows-scheduler/WindowsScheduler.csproj'
dotnet run --project $project -c Release -- decode $sample 10364 6.515 11.858
```

Compare the output with [decoded events](decoded-wakeup.txt). The decoder uses TraceEvent 4.0.2. It displays scheduler events for the requested native TID and time range in seconds since trace start. It reports switch-out, ready, and switch-in candidates and the ETL header's reported loss count. Match the candidates using the steps in the chapter. If two ReadyThread events occur before the next switch-in, inspect their flags and the intervening history in WPA before assigning the interval. If the wait started before recording, the trace cannot tell you its full duration.

To cross-check the joined row using Microsoft's CPU scheduling processor, run the file-based .NET app below. Its selection targets this published trace. See [the recorded result](traceprocessor-row.txt). The two readers differ by one nanosecond when representing two timestamps. Both give a ready delay of 35.455 microseconds.

```powershell
dotnet run --file evidence/native-labs/windows-etw/verify-processed-row.cs -- $sample
```

Open the ETL in WPA. In **CPU Usage (Precise)**, use **Utilization by Process, Thread**, group by **New Process**, **New Thread Id**, and **Switch-In Time**, then locate `devenv.exe (9104)`, TID `10364`, near `11.857615 s`. Check **Count = 1**, the two timestamps, and the **Ready** and **Waits** durations. Readying thread `5584` in `System` is the readying context for this exact row. [WPA wait-analysis columns](https://learn.microsoft.com/en-us/windows-hardware/test/wpt/optimizing-performance-and-responsiveness-exercise-3).

## Record the managed worker

```powershell
$out = Join-Path $env:TEMP 'book-windows-scheduler'
dotnet build $project -c Release -o $out
dotnet "$out/WindowsScheduler.dll" workload
```

The workload can run as a normal user. It starts a dedicated thread, holds a gate for approximately 250 ms after observing Windows' wait state, releases the gate, and joins the worker. Both native TIDs and the PID are printed. This mode was built and run on Windows with .NET 11.0.1. See [workload console capture](workload-console.txt).

For your own ETL, use the WPR steps in Chapter 4 with authorized kernel-profiling access. Save it to a new file and open it in WPA. Use the actual PID and native worker TID from your run. To inspect raw events, substitute your ETL path, TID, and time window in the `decode` command. Use a broad initial time range when you do not know when the wait occurred. The book's kernel output comes from the public ETL above. On the verification machine WPR refused kernel recording because the account lacks profiling access. The WPA steps were checked against Microsoft documentation and the joined scheduling data was verified through TraceProcessor. [WPR reference](https://learn.microsoft.com/en-us/windows-hardware/test/wpt/wpr-command-line-options).
