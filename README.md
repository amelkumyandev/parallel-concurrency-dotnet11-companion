# Parallel Programming and Concurrency

**C# 15 and .NET 11 · Armen Melkumyan**

[Download the complete companion ZIP](https://github.com/amelkumyandev/parallel-concurrency-dotnet11-companion/releases/download/v1.0.0/parallel-concurrency-companion-v1.0.0.zip) · [Release and SHA-256 checksum](https://github.com/amelkumyandev/parallel-concurrency-dotnet11-companion/releases/tag/v1.0.0) · [Chapter guide](#chapter-guide)

Find your chapter below to open its lab, see the related projects and compare your results with recorded runs. For the paperback, use **parallel-concurrency-companion-v1.0.0.zip** under **Assets**. Select this named file instead of the automatically generated source archives.

## Run your first lab

Extract the ZIP and open a terminal in the folder containing `src`, `evidence` and `README.md`. Use a .NET 11 SDK for the main projects. The [BenchmarkDotNet lab](evidence/handoff-benchmark/README.md) uses .NET 10. Some platform experiments have separate setup instructions.

```sh
dotnet --version
dotnet run --project src/chapters/ch01-execution-and-coordination -c Release -- --quickstart
```

Look for `B SinkRequested` before `A Acknowledged` in the overlapping run. Now try Chapter 8.

```sh
dotnet run --project src/chapters/advanced-labs -c Release -- 8
```

Replace the final **8** with any chapter number from **1 to 39**. Each chapter has a numbered lab in [AdvancedLabs](src/chapters/advanced-labs/Program.cs). Some chapters share a project. Use the method name in the table to find the exact example in its source file.

## Chapter guide

The **Lab source** column follows the chapter-number command above. The last column links to additional examples and project instructions. For a short scenario, run `dotnet run --project src/chapters/depth-labs -c Release -- 1` with a chapter number marked **Short lab**. For the seven additional experiments, see [commands and output](evidence/execution-labs/README.md).

| Chapter | Topic | Lab source | More examples and projects |
| ---: | --- | --- | --- |
| 1 | Execution and coordination | [AdmissionAsync](src/chapters/advanced-labs/Foundations.cs) | [Short lab](src/chapters/depth-labs/Foundations.cs) · [Quickstart](evidence/chapter-01-telemetry-timeline.md) |
| 2 | Work, span, and critical paths | [Greedy](src/chapters/advanced-labs/Foundations.cs) | [Short lab](src/chapters/depth-labs/Foundations.cs) · [DAG example](evidence/protocol-labs.md) |
| 3 | Scaling and queueing | [Queueing](src/chapters/advanced-labs/Foundations.cs) | [Short lab](src/chapters/depth-labs/Foundations.cs) |
| 4 | Threads on real hardware | [WakeAsync](src/chapters/advanced-labs/Foundations.cs) | [Short lab](src/chapters/depth-labs/Foundations.cs) · [Scheduler traces](evidence/native-labs/README.md) · [Thread priorities](evidence/native-labs/thread-priority/README.md) · [Windows ETW](evidence/native-labs/windows-etw/README.md) |
| 5 | Caches, coherence, and NUMA | [CacheLines](src/chapters/advanced-labs/Foundations.cs) | [Short lab](src/chapters/depth-labs/Foundations.cs) · [NUMA placement](evidence/native-labs/README.md) |
| 6 | The .NET memory model | [PublicationAsync](src/chapters/advanced-labs/Foundations.cs) | [Short lab](src/chapters/depth-labs/Foundations.cs) · [Memory model](evidence/memory-and-locks.md) |
| 7 | Managed threads and ambient context | [ContextAsync](src/chapters/advanced-labs/Foundations.cs) | [Short lab](src/chapters/depth-labs/Foundations.cs) · [CLR threads](evidence/core-depth/README.md) |
| 8 | ThreadPool scheduling | [PoolAsync](src/chapters/advanced-labs/Foundations.cs) | [ThreadPool](evidence/runtime-internals-labs.md) · [Counters and stacks](evidence/runtime-debug-captures/README.md) |
| 9 | From submitted work to execution | [SocketAsync](src/chapters/advanced-labs/Foundations.cs) | [Short lab](src/chapters/depth-labs/Foundations.cs) |
| 10 | Locks and ownership | [LocksAsync](src/chapters/advanced-labs/Coordination.cs) | [Short lab](src/chapters/depth-labs/Mechanisms.cs) · [Typed locks](evidence/memory-and-locks.md) |
| 11 | Coordination and signaling | [SignalsAsync](src/chapters/advanced-labs/Coordination.cs) | [Short lab](src/chapters/depth-labs/Mechanisms.cs) · [Permits](evidence/core-concurrency-examples.md) |
| 12 | Safety, liveness, and failure | [WaitGraph](src/chapters/advanced-labs/Coordination.cs) | [Short lab](src/chapters/depth-labs/Mechanisms.cs) · [Deadlocks](evidence/runtime-internals-labs.md) |
| 13 | Tasks, schedulers, and composition | [SchedulerAsync](src/chapters/advanced-labs/Coordination.cs) | [TaskFactory](evidence/core-depth/README.md) · [Scheduler](evidence/reference-depth-lab.md) · [scheduler-turns](evidence/execution-labs/scheduler-turns.txt) |
| 14 | Lowering and resumption | [PooledAwaitable](src/chapters/advanced-labs/Coordination.cs) | [Short lab](src/chapters/depth-labs/Mechanisms.cs) · [Generated IL](evidence/core-depth/README.md) · [await-paths](evidence/execution-labs/await-paths.txt) |
| 15 | Asynchronous lifetimes | [CancellationAsync](src/chapters/advanced-labs/Coordination.cs) | [Short lab](src/chapters/depth-labs/Mechanisms.cs) · [Cancellation](evidence/core-depth/README.md) · [observer](evidence/execution-labs/observer.txt) |
| 16 | Partitioning with TPL and PLINQ | [Partitioning](src/chapters/advanced-labs/Coordination.cs) | [Short lab](src/chapters/depth-labs/Mechanisms.cs) · [Parallel workers](evidence/runtime-internals-labs.md) |
| 17 | Reduction, search, sort, and divide-and-conquer | [Scan](src/chapters/advanced-labs/Coordination.cs) | [Short lab](src/chapters/depth-labs/Mechanisms.cs) · [Reduction](evidence/core-concurrency-examples.md) |
| 18 | Concurrent collections in practice | [Eviction](src/chapters/advanced-labs/Coordination.cs) | [Short lab](src/chapters/depth-labs/Mechanisms.cs) · [factories](evidence/execution-labs/factories.txt) |
| 19 | Inside .NET concurrent collections | [TableGenerationAsync](src/chapters/advanced-labs/Structures.cs) | [Concurrent collections](evidence/reference-depth-lab.md) · [Capacity waits](evidence/runtime-internals-labs.md) |
| 20 | Compare-and-swap, histories, and progress | [CasHistory](src/chapters/advanced-labs/Structures.cs) | [Short lab](src/chapters/depth-labs/Correctness.cs) · [Bounded counter](evidence/core-concurrency-examples.md) · [aba](evidence/execution-labs/aba.txt) |
| 21 | Non-blocking stacks, queues, and rings | [StackAndSnapshot](src/chapters/advanced-labs/Structures.cs) | [Short lab](src/chapters/depth-labs/Correctness.cs) |
| 22 | Reclamation and object lifetime | [Reclamation](src/chapters/advanced-labs/Structures.cs) | [Short lab](src/chapters/depth-labs/Correctness.cs) |
| 23 | Bounded channels and mailboxes | [ChannelModesAsync](src/chapters/advanced-labs/Structures.cs) | [Short lab](src/chapters/depth-labs/Mechanisms.cs) · [Full queues](evidence/protocol-labs.md) · [two-slots](evidence/execution-labs/two-slots.txt) |
| 24 | Streaming pipelines and actor coordination | [PipelineAsync](src/chapters/advanced-labs/Structures.cs) | [Dataflow](evidence/reference-depth-lab.md) · [Pipes](evidence/protocol-labs.md) |
| 25 | Managed and native memory under concurrency | [Retention](src/chapters/advanced-labs/Structures.cs) | [Short lab](src/chapters/depth-labs/Correctness.cs) · [Memory safety](evidence/memory-safety-probe) |
| 26 | Locality, vectorization, and contention | [VectorKernel](src/chapters/advanced-labs/Structures.cs) | [Short lab](src/chapters/depth-labs/Correctness.cs) · [SIMD assembly](evidence/academic/simd-jit.txt) |
| 27 | Reproducing and exploring interleavings | [Explore](src/chapters/advanced-labs/Evidence.cs) | [Short lab](src/chapters/depth-labs/Correctness.cs) · [Admission race](evidence/protocol-labs.md) |
| 28 | Proof obligations and executable models | [Model](src/chapters/advanced-labs/Evidence.cs) | [Short lab](src/chapters/depth-labs/Correctness.cs) · [Model checker](evidence/academic/README.md) |
| 29 | Experiments and statistical interpretation | [Measure](src/chapters/advanced-labs/Evidence.cs) | [Short lab](src/chapters/depth-labs/Systems.cs) · [BenchmarkDotNet](evidence/handoff-benchmark/README.md) |
| 30 | Diagnosing contention and starvation | [DiagnoseAsync](src/chapters/advanced-labs/Evidence.cs) | [Short lab](src/chapters/depth-labs/Systems.cs) · [Counters and stacks](evidence/runtime-debug-captures/README.md) · [Traces and dumps](evidence/runtime-trace-dump-captures/README.md) |
| 31 | Failure investigations | [IncidentAsync](src/chapters/advanced-labs/Evidence.cs) | [Short lab](src/chapters/depth-labs/Systems.cs) |
| 32 | Admission, isolation, and overload | [Feedback](src/chapters/advanced-labs/Evidence.cs) | [Short lab](src/chapters/depth-labs/Systems.cs) |
| 33 | Coordination across processes | [DeliveryAsync](src/chapters/advanced-labs/Evidence.cs) | [Short lab](src/chapters/depth-labs/Systems.cs) · [Delivery](evidence/protocol-labs.md) |
| 34 | Telemetry processing engine and low-latency event path | [TelemetryAsync](src/chapters/advanced-labs/Capstones.cs) | [Capstone](src/projects/telemetry) · [Load tests](evidence/telemetry-load.md) · [Deadline results](evidence/execution-labs/README.md) · [service-bound](evidence/execution-labs/service-bound.txt) |
| 35 | Snapshot store and asynchronous request orchestrator | [SupervisorsAsync](src/chapters/advanced-labs/Capstones.cs) | [Capstone](src/projects/snapshots-and-orchestration) |
| 36 | Parallel analytics and batched inference | [InferenceAsync](src/chapters/advanced-labs/Capstones.cs) | [Capstone](src/projects/analytics-and-inference) |
| 37 | Choosing a concurrency design under constraints | [Decision](src/chapters/advanced-labs/Capstones.cs) | [Short lab](src/chapters/depth-labs/Systems.cs) |
| 38 | Emerging workloads and the release horizon | [UpgradeAsync](src/chapters/advanced-labs/Capstones.cs) | [Short lab](src/chapters/depth-labs/Systems.cs) · [SDK comparison](evidence/release-probes/README.md) |
| 39 | Processes, structure, and internals | [DescendantAsync](src/chapters/advanced-labs/Capstones.cs) | [Process supervisor](evidence/process-internals-lab.md) |

## Compare your results

- [Chapter labs on Windows](evidence/execution-labs/advanced-windows.txt) and [the original Linux run](evidence/academic/linux-all.txt) include a pass marker for each chapter. Expect timings, addresses and thread identifiers to vary.
- [Short lab results and capstone commands](evidence/complete-depth-labs.md) cover the 31 short scenarios and the end-to-end projects in Chapters 34–36.
- [Additional controls](src/chapters/boundaries/Program.cs) exercise context flow, cancellation, equality and channel cleanup. Compare the [recorded results](evidence/execution-labs/companion-checks.txt).
- [Runtime comparisons](evidence/academic/README.md) include instructions for model checking and SIMD disassembly. See the [release map](research/release-analysis.md) for SDK-specific behavior.
