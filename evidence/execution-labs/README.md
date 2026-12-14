# Experiments in scheduling, ownership and overload

Run from the extracted companion root. These results were recorded on Windows x64 using SDK 11.0.101 and runtime 11.0.1 in Release mode. The [source](../../src/chapters/core-depth/BoundaryLabs.cs) controls the critical transitions with explicit gates or a constructed order. A timeout is a guard against a stalled lab.

~~~powershell
$modes = 'scheduler-turns','await-paths','observer','factories','aba','two-slots','service-bound'
foreach ($mode in $modes) {
    dotnet run --project src/chapters/core-depth -c Release -- $mode
    if ($LASTEXITCODE -ne 0) { throw "Check failed for $mode" }
}
~~~

| Chapter and recording | Prediction to check | Scope |
| --- | --- | --- |
| 13 [Exclusive turns](scheduler-turns.txt) | B updates the version while A is suspended. | One exclusive scheduler serializes individual turns. The check and update remain together. |
| 14 [Two await paths](await-paths.txt) | The caller marker moves while the answer remains 42. | The order says nothing about thread identity. |
| 15 [Late failure](observer.txt) | One observer cancels, the owner receives the fault. | The observer token is passed only to WaitAsync. |
| 18 [Concurrent factories](factories.txt) | Both factories enter, only the published Lazy initializes. | The barrier forces a specific race. Eviction could start a new generation. |
| 20 [ABA](aba.txt) | Reinstalling the same reference admits a stale change. | A deliberate interleaving models the race. |
| 23 [Two slots](two-slots.txt) | Two readiness observations do not reserve two slots. | A second test distinguishes three different discarded IDs. |
| 34 [Service bound](service-bound.txt) | Slots limit admission. Sinks limit service. | Eight offers arrive together. Ticks are logical. |

Run `dotnet run --project src/chapters/advanced-labs -c Release -- all` for the [39 chapter checks](advanced-windows.txt). Run `dotnet run --project src/chapters/boundaries -c Release` for [additional controls](companion-checks.txt) covering context flow, task joins, pooled versions, arithmetic, equality and disposal. The version-wrap experiment inspects a counter. Never consume a stale pooled ValueTask.

## Measure deadline outcomes independently

~~~powershell
$run = Join-Path $PWD ([guid]::NewGuid().ToString())
dotnet run --project src/projects/telemetry -c Release -- --capacity $run
if ($LASTEXITCODE -ne 0) { throw "Capacity run failed" }
./src/projects/telemetry/Check-Capacity.ps1 -Directory $run
./src/projects/telemetry/Check-Capacity.ps1 -Directory evidence/execution-labs
~~~

The [event ledger](events.csv) contains 5,940 offers. Group by round and capacity, then use each event ID once. The [checker output](check.txt) reconciles the [nine windows](summary.csv). The timer starts at the offer inside the ledger lock. The finish timestamp records the simulated sink outcome. Rejected IDs have no dequeue or finish timestamp. The deadline is one second, inclusive. The earlier 200 ms criterion in the book applies to the 95th percentile of queue age.

In round one, increasing capacity from 16 to 128 raised stores from 99 to 211. On-time stores fell from 99 to 18. Compare those counts with the same 660 offers per window. For a rate, divide on-time stores by elapsed seconds, including drain. That gives approximately 27.7 and 2.5 on-time stores per second. The sink and arrivals are simulated. These measurements describe this run and workload.

## API contracts

Use the [scheduler documentation](https://learn.microsoft.com/en-us/dotnet/api/system.threading.tasks.concurrentexclusiveschedulerpair.exclusivescheduler) and [ConfigureAwait FAQ](https://devblogs.microsoft.com/dotnet/configureawait-faq/) to distinguish scheduler choice from suspension. Compare the observer with [Task.WaitAsync](https://learn.microsoft.com/en-us/dotnet/api/system.threading.tasks.task.waitasync). Check the publication rules for [GetOrAdd](https://learn.microsoft.com/en-us/dotnet/api/system.collections.concurrent.concurrentdictionary-2.getoradd) and [LazyThreadSafetyMode](https://learn.microsoft.com/en-us/dotnet/api/system.threading.lazythreadsafetymode). For the last two controls, see [reference comparison in CompareExchange](https://learn.microsoft.com/en-us/dotnet/api/system.threading.interlocked.compareexchange) and [bounded channel modes](https://learn.microsoft.com/en-us/dotnet/core/extensions/channels).
