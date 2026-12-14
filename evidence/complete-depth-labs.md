# Chapter examples and end-to-end projects

Use the .NET 11 SDK from the repository root. The [chapter companion](../src/chapters/depth-labs/DepthLabs.csproj) accepts a chapter number or `all` and exits nonzero if an assertion fails. Its gates control ordering. Watchdogs bound unexpected waits.

~~~powershell
dotnet build src/chapters/depth-labs/DepthLabs.csproj -c Release -warnaserror
dotnet run --project src/chapters/depth-labs/DepthLabs.csproj -c Release -- all
dotnet run --project src/chapters/depth-labs/DepthLabs.csproj -c Release -- 21
~~~

## Chapter scenarios

| Chapter | Source | Observed outcome |
| --- | --- | --- |
| 1 | [Foundations.cs](../src/chapters/depth-labs/Foundations.cs) | Two receipts were accepted and only receipt 10 entered the acknowledged state |
| 2 | [Foundations.cs](../src/chapters/depth-labs/Foundations.cs) | Work 12, span 8 and a two-worker schedule of 8 |
| 3 | [Foundations.cs](../src/chapters/depth-labs/Foundations.cs) | Occupancy integral and in-window residence sum each equal seven item-ticks |
| 4 | [Foundations.cs](../src/chapters/depth-labs/Foundations.cs) | The waiting worker remains alive until it is released and joined |
| 5 | [Foundations.cs](../src/chapters/depth-labs/Foundations.cs) | Explicit-layout offsets of 8 and 64 bytes |
| 6 | [Foundations.cs](../src/chapters/depth-labs/Foundations.cs) | Acquire observes version 7 and limit 35 from a single publication |
| 7 | [Foundations.cs](../src/chapters/depth-labs/Foundations.cs) | Captured, suppressed and later caller ambient values match the predicted scopes |
| 9 | [Foundations.cs](../src/chapters/depth-labs/Foundations.cs) | TCP receive is initially pending, supplies the bytes in order and reports orderly EOF |
| 10 | [Mechanisms.cs](../src/chapters/depth-labs/Mechanisms.cs) | Opposite transfers both finish and the two balances return to 1,000 |
| 11 | [Mechanisms.cs](../src/chapters/depth-labs/Mechanisms.cs) | One waiter cancels. One takes the released permit and returns it |
| 12 | [Mechanisms.cs](../src/chapters/depth-labs/Mechanisms.cs) | The graph contains the three-party cycle until the edge is removed |
| 14 | [Mechanisms.cs](../src/chapters/depth-labs/Mechanisms.cs) | The compiled state machine has a builder. Inline and suspended paths return 42 |
| 15 | [Mechanisms.cs](../src/chapters/depth-labs/Mechanisms.cs) | Break and cancellation each trigger one iterator cleanup |
| 16 | [Mechanisms.cs](../src/chapters/depth-labs/Mechanisms.cs) | Range loop and ordered PLINQ match the scalar reference at all 257 positions |
| 17 | [Mechanisms.cs](../src/chapters/depth-labs/Mechanisms.cs) | Inclusive prefix scan produces 2, 9, 10, 15, 19, 22, 28 |
| 18 | [Mechanisms.cs](../src/chapters/depth-labs/Mechanisms.cs) | One shared load runs. Cancelling one observer leaves the other result intact |
| 20 | [Correctness.cs](../src/chapters/depth-labs/Correctness.cs) | Exactly 12 of 200 attempts consume the 12-unit budget |
| 21 | [Correctness.cs](../src/chapters/depth-labs/Correctness.cs) | A later producer repairs the lagging tail. Both items arrive in FIFO order before the first enqueuer resumes |
| 22 | [Correctness.cs](../src/chapters/depth-labs/Correctness.cs) | The model marks 0, then 1, then 2 nodes reclaimable as readers leave |
| 23 | [Mechanisms.cs](../src/chapters/depth-labs/Mechanisms.cs) | The cancelled write never appears. The channel drains 1 and 3 before its reader completes |
| 25 | [Correctness.cs](../src/chapters/depth-labs/Correctness.cs) | A borrower consumes 64 bytes and obtains 448 before the owner is disposed |
| 26 | [Correctness.cs](../src/chapters/depth-labs/Correctness.cs) | Scalar and vector sums are both 9,453, including the final partial vector’s values |
| 27 | [Correctness.cs](../src/chapters/depth-labs/Correctness.cs) | Broken variant loses one increment. The atomic variant preserves both |
| 28 | [Correctness.cs](../src/chapters/depth-labs/Correctness.cs) | FIFO history search accepts the overlap and rejects the disjoint history |
| 29 | [Systems.cs](../src/chapters/depth-labs/Systems.cs) | Completion-only P95 is 10 ticks and 1 of 5 offered items meets its deadline |
| 30 | [Systems.cs](../src/chapters/depth-labs/Systems.cs) | The listener observes Offered, Admitted, and Completed for one request in that order |
| 31 | [Systems.cs](../src/chapters/depth-labs/Systems.cs) | Injected failure strands a permit without cleanup. The repair returns it |
| 32 | [Systems.cs](../src/chapters/depth-labs/Systems.cs) | Tenant and global limits hold. Releasing a lease admits another tenant |
| 33 | [Systems.cs](../src/chapters/depth-labs/Systems.cs) | Two destination processes and a lost acknowledgment leave exactly one journal record |
| 37 | [Systems.cs](../src/chapters/depth-labs/Systems.cs) | At equal occupancy, global admission accepts IDs 0 and 1 while the reservation variant accepts 0 and 3 |
| 38 | [Systems.cs](../src/chapters/depth-labs/Systems.cs) | The result oracle accepts all 201 equivalent outputs and detects the planted duplicate |

The previously expanded Chapters 8, 13, 19 and 24 retain their separate [runtime fixtures](runtime-internals-labs.md), [reference-depth fixture](reference-depth-lab.md) and [core examples](core-concurrency-examples.md).

## End-to-end projects

~~~powershell
dotnet run --project src/projects/telemetry/Telemetry.csproj -c Release
dotnet run --project src/projects/snapshots-and-orchestration/SnapshotsAndOrchestration.csproj -c Release
dotnet run --project src/projects/analytics-and-inference/AnalyticsAndInference.csproj -c Release
~~~

| Chapter and project | Input, execution and failure checks |
| --- | --- |
| 34A. [Telemetry ingestion and drain](../src/projects/telemetry/Program.cs) | Offers five IDs. Four are accepted, one is rejected, three are stored and the injected sink failure terminates one accepted ID |
| 34B. [Bounded channel and SPSC event paths](../src/projects/telemetry/Program.cs) | Both admit 0 through 3 and refuse 4 and 5 before the consumers open. The ring crosses signed position rollover using the same [shared ring implementation](../src/shared/SpscRing.cs) as the core lab |
| 35C. [Versioned snapshot store](../src/projects/snapshots-and-orchestration/Program.cs) | Held and current generations each total 10. A deliberately mixed read totals 20 |
| 35D. [Bounded request orchestrator](../src/projects/snapshots-and-orchestration/Program.cs) | Two successes, one timeout and one failure. Five attempts include one retry, and all permits return |
| 36E. [Partitioned analytics](../src/projects/analytics-and-inference/Program.cs) | 10,003 values across 10 blocks produce 89,982, equal to the scalar reference. Pre-cancellation prevents delegate execution |
| 36F. [Bounded batch scorer](../src/projects/analytics-and-inference/Program.cs) | Batches of three and one match the scalar scores. One cancelled and one expired item are skipped. Separate fault injection resolves both affected promises |

## Code-generation and diagnostic captures

The Chapter 14 Release assembly was inspected by decoding `FinishAsync` and its attributed state machine’s method body with `GetILAsByteArray`. The observed IL shows `get_IsCompleted` at offset 0034 and `AwaitUnsafeOnCompleted` at 0054 in `MoveNext`. The x64 JIT listing of that method includes `GetStateMachineBox` and the configured task awaiter registration on the suspension path. These offsets belong to that assembly. The following capture disables tiering and filters to `MoveNext` methods in the lab assembly. Use a fresh PowerShell session for each capture.

~~~powershell
dotnet build src/chapters/depth-labs/DepthLabs.csproj -c Release
$env:DOTNET_JitDisasm = '*MoveNext*'
$env:DOTNET_JitDisasmAssemblies = 'DepthLabs'
$env:DOTNET_TieredCompilation = '0'
$env:DOTNET_JitStdOutFile = Join-Path (Get-Location) 'chapter14-native.txt'
dotnet src/chapters/depth-labs/bin/Release/net11.0/DepthLabs.dll 14
~~~

Chapter 30’s listener checked the event sequence and request ID. A separate EventPipe run produced a 383,970-byte nettrace with provider and event names in its metadata. The in-process check verifies payload and order. The trace-file check establishes capture of the configured provider metadata and is independent of any claim about runtime starvation.

~~~powershell
dotnet build src/chapters/depth-labs/DepthLabs.csproj -c Release
$env:DOTNET_EnableEventPipe = '1'
$env:DOTNET_EventPipeConfig = 'DefinitiveGuide-Admission:0xFFFFFFFFFFFFFFFF:4'
$env:DOTNET_EventPipeOutputPath = Join-Path (Get-Location) 'chapter30.nettrace'
dotnet src/chapters/depth-labs/bin/Release/net11.0/DepthLabs.dll 30
~~~

## Verification scope

SDK 11.0.101, runtime 11.0.1, C# 15, Windows x64. The new chapter project and the three capstone projects built Release with warnings treated as errors. Each completed five successful runs with identical assertion output. The core examples also passed after sharing the SPSC implementation. The examples establish the named functional outcomes for local fixtures. Hardware-specific timing, cross-platform parity, sustained load, externally durable failure recovery, and a real inference provider require separate qualification.
