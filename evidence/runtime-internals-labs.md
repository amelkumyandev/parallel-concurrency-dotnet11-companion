# Runtime internals demonstrations

The [runtime internals project](../src/chapters/runtime-internals/RuntimeInternals.csproj) accompanies the ThreadPool, task scheduling, deadlock and incident diagnosis chapters. Each invocation is a separate process. The three pool tests use the portable pool and set one or two worker slots inside their process. The other modes use the normal configured limits.

For attachment commands and before-and-after `dotnet-counters` and `dotnet-stack` reports, see the [Chapter 30 diagnostic captures](runtime-debug-captures/README.md).

## Reproduce

Use a .NET 11 SDK from the repository root.

```powershell
dotnet run --project src/chapters/runtime-internals/RuntimeInternals.csproj -c Release -- pool-blocking
dotnet run --project src/chapters/runtime-internals/RuntimeInternals.csproj -c Release -- pool-await
dotnet run --project src/chapters/runtime-internals/RuntimeInternals.csproj -c Release -- pool-spare
dotnet run --project src/chapters/runtime-internals/RuntimeInternals.csproj -c Release -- deadlock
dotnet run --project src/chapters/runtime-internals/RuntimeInternals.csproj -c Release -- async-cycle
dotnet run --project src/chapters/runtime-internals/RuntimeInternals.csproj -c Release -- context
dotnet run --project src/chapters/runtime-internals/RuntimeInternals.csproj -c Release -- scheduler
dotnet run --project src/chapters/runtime-internals/RuntimeInternals.csproj -c Release -- scheduler-deadlock
dotnet run --project src/chapters/runtime-internals/RuntimeInternals.csproj -c Release -- collection-deadlock
dotnet run --project src/chapters/runtime-internals/RuntimeInternals.csproj -c Release -- parallel
```

## Observations

Validated with SDK 11.0.101, runtime 11.0.1, C# 15, and Windows x64. Release compiled with zero warnings and zero errors with warnings treated as errors. All ten modes passed. The two added cycle fixtures each produced identical output in five consecutive runs before the full-project check.

| Fixture | Verified assertion |
| --- | --- |
| Blocking wait at a worker maximum of one | The handler’s timed wait ended first. Once the worker was free, it ran the callback that completes the promise |
| Asynchronous wait at the same limit | The handler suspended, and the one worker could run the queued completion and resume the handler |
| Blocking wait with a second worker | Another eligible worker ran the ready callback while the first worker waited |
| Opposite and common acquisition order | Opposite order left both asynchronous permit waits pending. A controlled cancellation returned one held permit and let the other caller finish. A shared order let both finish without rescue |
| Async-only completion cycle | Unrelated pool work finished while both methods awaited each other's terminal signal. Controlled cancellation broke the cycle. A separate one-way graph completed after an independent input |
| Single-thread synchronization context | After the external signal, the continuation was posted and the parent task remained pending. Running the posted callback on the owner thread completed the task |
| Explicit serial scheduler | The outer StartNew task completed while its async operation was pending. Ordinary await resumed on the selected scheduler. HideScheduler changed the exposed scheduler while the delegate remained on the same dedicated worker |
| Context flow | ConfigureAwait(false) skipped the custom scheduler on the selected suspended await and the AsyncLocal request identifier was still present |
| Default LongRunning | A synchronous delegate ran outside the worker pool in the selected default scheduler configuration |
| One-lane scheduler dependency | The child remained pending while a parent waited on the only lane. After timeout and return, the child ran on that lane. With an async parent the child ran and the parent resumed on the same lane |
| Bounded collection and application lock | The consumer observed the gate was held and the producer timed out while adding to the full collection under that gate. After release the consumer freed capacity. Adding outside the gate let both operations complete |
| Parallel.ForEachAsync | Two bodies simultaneously remained pending with the configured degree of two. After releasing them, the loop visited five indices exactly once and the checked observation stayed within the degree budget |

The fixtures establish observed ordering, dispatch, ownership and repair outcomes. The shutdown paths keep each deliberate stall finite. The 300 ms wait bounds the single-worker blocking demo and supplies no capacity estimate. The [progress examples](../src/chapters/runtime-internals/ProgressExamples.cs) use async semaphore waits, task promises, and a one-thread context to make those dependencies observable. The [tagged ThreadPool queue source](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/Threading/ThreadPoolWorkQueue.cs) and [Task source](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/Threading/Tasks/Task.cs) explain framework internals that the public-API fixtures do not instrument.
