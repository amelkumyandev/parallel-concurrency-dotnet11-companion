# Trace and dump captures for the Chapter 30 labs

Each run used Windows x64, .NET SDK 11.0.101, runtime 11.0.1, `dotnet-trace` and `dotnet-dump` 10.0.750501, and TraceEvent 4.0.2. These files contain the trace reader’s decoded events and the analyzer’s output. Personal workspace and temporary paths have been abbreviated. Memory addresses, thread IDs, event payload values, and elapsed times come from the captured runs. The script produces the original `.nettrace` and heap-dump files locally.

| Mode | Lab markers | Trace events | Dump analysis |
| --- | --- | --- | --- |
| `pool-blocking` | [stdout](pool-blocking/lab.txt) | [events](pool-blocking/wait-events.txt) | [SOS](pool-blocking/dump-analysis.txt) |
| `pool-await` | [stdout](pool-await/lab.txt) | [events](pool-await/wait-events.txt) | [SOS](pool-await/dump-analysis.txt) |
| `scheduler-blocking` | [stdout](scheduler-blocking/lab.txt) | [events](scheduler-blocking/wait-events.txt) | [SOS](scheduler-blocking/dump-analysis.txt) |
| `scheduler-await` | [stdout](scheduler-await/lab.txt) | [events](scheduler-await/wait-events.txt) | [SOS](scheduler-await/dump-analysis.txt) |
| `async-cycle` | [stdout](async-cycle/lab.txt) | [events](async-cycle/wait-events.txt) | [SOS](async-cycle/dump-analysis.txt) |
| `async-one-way` | [stdout](async-one-way/lab.txt) | [events](async-one-way/wait-events.txt) | [SOS](async-one-way/dump-analysis.txt) |
| `collection-blocking` | [stdout](collection-blocking/lab.txt) | [events](collection-blocking/wait-events.txt) | [SOS](collection-blocking/dump-analysis.txt) |
| `collection-reordered` | [stdout](collection-reordered/lab.txt) | [events](collection-reordered/wait-events.txt) | [SOS](collection-reordered/dump-analysis.txt) |

Each directory also includes `trace-collect.txt` and `dump-collect.txt`. The focused SOS commands produced [the collection lock and gate objects](collection-blocking/lock-objects.txt), [both async completion sources](async-cycle/dependency-objects.txt), and [the repaired async statistics table](async-one-way/async-stats.txt).

## Reproduce

Use the repository root, a .NET 11 SDK, and the same account for the diagnostic tools and the target. Install the two tools into an empty tools directory or reuse an existing installation of the pinned versions.

```powershell
$lab = 'src/chapters/runtime-internals'
$reader = 'src/chapters/runtime-trace-reader'
$tools = Join-Path $env:TEMP 'book-dotnet-diagnostics'
dotnet tool install dotnet-trace --tool-path $tools --version 10.0.750501
dotnet tool install dotnet-dump --tool-path $tools --version 10.0.750501
dotnet build "$lab/RuntimeInternals.csproj" -c Release
dotnet build "$reader/RuntimeTraceReader.csproj" -c Release
$capture = Join-Path $env:TEMP "book-waits-$([guid]::NewGuid())"
& "$lab/Capture-Diagnostics.ps1" -TraceAndDump `
  -OutputDirectory $capture -ToolDirectory $tools
```

The script starts a separate target for each mode. The lab waits at `ATTACH` until EventPipe enables its application provider. The script takes a heap dump at `READY`. Creating the release file ends the held state while the trace is still open. The reader extracts runtime wait-handle and contention events and the lab’s markers. The analyzer saves `clrthreads`, `syncblk`, `clrstack -all`, and `dumpasync --type FinishAfterAsync --fields`.

For the collection case, open the faulty dump and use `dumpobj` with the `AssociatedObjectID` from the managed contention event and the application gate address from `syncblk`. For the async case, use `dumpobj` on each `done` reference printed by `dumpasync`. Object addresses are specific to the process and capture. The initial and repaired snapshots use different processes, and the measured intervals include the controlled hold and diagnostic overhead.
