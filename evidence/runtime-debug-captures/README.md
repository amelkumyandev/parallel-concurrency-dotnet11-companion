# ThreadPool and deadlock diagnostic captures

Chapter 30 uses these runs. Each row points to stdout from the runtime-internals lab, the `dotnet-counters collect` CSV, and the full managed `dotnet-stack report`. The faulty target remained at its marked stage until collection ended. Repaired targets passed their result assertions before `READY`. The `READY` decimal PID identifies the target process. The stack report uses hexadecimal thread IDs within that target.

The same modes also have [trace and heap-dump captures](../runtime-trace-dump-captures/README.md) with event timelines, monitor owner evidence, and async heap objects.

| Mode | Lab output | Counters | Managed stacks |
| --- | --- | --- | --- |
| `pool-blocking` | [lab](pool-blocking/lab.txt) | [CSV](pool-blocking/counters.csv) | [stack](pool-blocking/stack.txt) |
| `pool-await` | [lab](pool-await/lab.txt) | [CSV](pool-await/counters.csv) | [stack](pool-await/stack.txt) |
| `scheduler-blocking` | [lab](scheduler-blocking/lab.txt) | [CSV](scheduler-blocking/counters.csv) | [stack](scheduler-blocking/stack.txt) |
| `scheduler-await` | [lab](scheduler-await/lab.txt) | [CSV](scheduler-await/counters.csv) | [stack](scheduler-await/stack.txt) |
| `async-cycle` | [lab](async-cycle/lab.txt) | [CSV](async-cycle/counters.csv) | [stack](async-cycle/stack.txt) |
| `async-one-way` | [lab](async-one-way/lab.txt) | [CSV](async-one-way/counters.csv) | [stack](async-one-way/stack.txt) |
| `collection-blocking` | [lab](collection-blocking/lab.txt) | [CSV](collection-blocking/counters.csv) | [stack](collection-blocking/stack.txt) |
| `collection-reordered` | [lab](collection-reordered/lab.txt) | [CSV](collection-reordered/counters.csv) | [stack](collection-reordered/stack.txt) |

## Reproduce on Windows

The captured processes ran on Windows x64 with SDK 11.0.101 and `Microsoft.NETCore.App` 11.0.1. Both diagnostic tools reported `10.0.750501+ad724c4b85e7ae775e42f393c6e95a7557a57954`. Use the repository root and the same account for tools and target. The local tools go in a temporary folder. Use a new output directory for each pass.

```powershell
$lab = 'src/chapters/runtime-internals'
$tools = Join-Path $env:TEMP 'book-dotnet-diagnostics'
dotnet build "$lab/RuntimeInternals.csproj" -c Release
dotnet tool install dotnet-counters --tool-path $tools --version 10.0.750501
dotnet tool install dotnet-stack --tool-path $tools --version 10.0.750501
$capture = Join-Path $env:TEMP "book-captures-$([guid]::NewGuid())"
& "$lab/Capture-Diagnostics.ps1" -OutputDirectory $capture -ToolDirectory $tools
```

The script takes six seconds of `System.Runtime` readings at one-second intervals, then attaches `dotnet-stack` before letting the lab leave the observation window. `dotnet.thread_pool.work_item.count` appears as a one-second rate in these CSVs. Each published file contains six samples of queue length and pool thread count and five completed-work rate samples. In the three deadlock pairs, a timer submits independent ThreadPool probes every 250 ms. Its terminal count records completed probe callbacks separately from the aggregate runtime counter. The single-request pool pair has no probes. The first observed point for its repaired run comes after the request has completed.

The raw thread order, IDs, timestamps and individual samples can vary on another run. The lab asserts the dependency and terminal outcomes. CPU usage and performance benchmarking are outside these captures.
