# Core concurrency examples

The [companion project](../src/chapters/core-concurrency-examples/ConcurrencyExamples.csproj) exercises seven functional fixtures from the manuscript. The build used C# 15, SDK 11.0.101, and Microsoft.NETCore.App 11.0.1 on Windows x64. The Release build completed with zero warnings and zero errors. One initial execution and 20 repeat executions produced the same passing outcomes.

Run from the repository root using the .NET 11 SDK.

```shell
dotnet run --project src/chapters/core-concurrency-examples/ConcurrencyExamples.csproj -c Release
```

| Chapter | Checked behavior | Evidence scope |
| --- | --- | --- |
| Chapter 6, §6.8 | A consumer reads the reference payload after observing the ready marker through `Volatile.Read` | The fixture observes the synchronized result, while the chapter supplies the ordering argument |
| Chapter 11, §11.3 | Cancellation before acquisition leaves capacity unchanged, and cancellation after acquisition releases the held permit | Both paths use a semaphore with capacity one |
| Chapter 13, §13.5 | The first completed child is observed and the join reports the controlled fault and cancellation dispositions | The harness observes the successful child before releasing the faulted and canceled children |
| Chapter 15, §§15.1–15.2 | The caller’s canceled wait and the child’s later successful completion remain separate outcomes | A promise-based child is completed by its fixture owner |
| Chapter 17, §§17.1 and 17.5 | Four disjoint intervals produce the exact specified sums at lengths 0, 1, 13, and 1,024. The binary64 groupings yield 1 and 0 | The integer fixture checks deterministic inputs and the floating-point fixture checks one concrete grouping |
| Chapter 20, §20.6 | A conditional decrement makes 128 successful updates from 512 attempts and ends at zero | The fixture checks accounting under the executed schedules. The chapter states the progress argument |
| Chapters 19 and 34, §§19.12 and 34.5–34.8 | A bounded channel and teaching SPSC ring agree at empty and full boundaries. The ring crosses signed position rollover and transfers 5,000 ordered items in a concurrent run | Immediate rejection with a single logical producer and consumer, using integer payloads. Performance and the complete project’s drain and failure scenarios are separate experiments |

See the [release probes](release-probes/README.md) for version-specific checks, the [Chapter 29 handoff benchmark](handoff-benchmark/README.md) for a timed microbenchmark, and the [Chapter 34 load results](telemetry-load.md) for the paced telemetry fixture.
