# Chapter 1 execution record

This record supports the Chapter 1 quickstart and the full ordering example in §1.6. The program uses two fixed events and a gated, in-process sink. Each value in the position column is an ordinal transition number.

```powershell
dotnet run --project src/chapters/ch01-execution-and-coordination -c Release -- --quickstart
dotnet run --project src/chapters/ch01-execution-and-coordination -c Release -- --quickstart --ack-b-first
```

The [quickstart capture](chapter-01-quickstart.txt) shows A acknowledging at step 11 in the overlapping run. The [B-first capture](chapter-01-quickstart-b-first.txt) keeps B’s sink request at step 10 and moves B’s acknowledgment to step 11. Both runs verify the full trace before printing the abbreviated view.

## Build and execution

- SDK 11.0.101, Microsoft.NETCore.App 11.0.1, C# 15.0, Windows build 26300, win-x64.
- Release build with warnings treated as errors. The build completed with zero warnings and zero errors.
- The documented `dotnet run` entry point and 25 subsequent executions of the resulting assembly all exited successfully. Each produced the same two traces and reported both schedules passing their assertions.
- The program checks the full stage sequence for each event, the submitted reading, and the cross-event ordering required by each schedule.

Run from the repository root using a .NET 11 SDK. Use a writable temporary directory for the argument to `--artifacts-path` if you want to keep the build outputs separate.

```shell
dotnet build src/chapters/ch01-execution-and-coordination/TelemetryTimeline.csproj -c Release -warnaserror
dotnet run --project src/chapters/ch01-execution-and-coordination/TelemetryTimeline.csproj -c Release
```

## Observed output

```text
Serial processing
 1  A  Offered
 2  B  Offered
 3  A  Accepted
 4  A  ParseStarted
 5  A  ParseCompleted
 6  A  SinkRequested reading=21
 7  A  Acknowledged
 8  B  Accepted
 9  B  ParseStarted
10  B  ParseCompleted
11  B  SinkRequested reading=34
12  B  Acknowledged
Timeline assertions passed.

Overlapping acknowledgment waits
 1  A  Offered
 2  B  Offered
 3  A  Accepted
 4  A  ParseStarted
 5  A  ParseCompleted
 6  A  SinkRequested reading=21
 7  B  Accepted
 8  B  ParseStarted
 9  B  ParseCompleted
10  B  SinkRequested reading=34
11  A  Acknowledged
12  B  Acknowledged
Timeline assertions passed.
```

The serial schedule places A’s acknowledgment at position 7 and B’s admission at 8. The overlapping schedule places B’s sink request at 10 and A’s acknowledgment at 11. Both schedules preserve each event’s internal order. These executions validate the controlled ordering on the stated configuration. Latency, throughput, and CPU occupancy require timed or scheduler-level observations.
