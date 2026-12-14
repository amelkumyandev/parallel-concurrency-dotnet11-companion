# Runtime and Dataflow examples

The [standalone console project](../src/chapters/reference-depth/ReferenceDepth.csproj) accompanies Chapters 13, 19, and 24. Use the .NET 11 SDK and run from the repository root.

~~~powershell
dotnet build src/chapters/reference-depth/ReferenceDepth.csproj -c Release -warnaserror
dotnet run --project src/chapters/reference-depth/ReferenceDepth.csproj -c Release --no-build
~~~

| Check | Controlled input | Verified outcome |
| --- | --- | --- |
| Single-lock bounded FIFO | A two-slot array accepts null and B, rejects a third write, then accepts C after one read | Null is an ordinary payload. The later reads yield B and C in that order. An empty read fails |
| Framework FIFO | Two producers each write an increasing sequence of 2,048 records. One consumer drains after the writers finish | Exactly 4,096 records are removed. Each writer’s order is preserved |
| Task composition | Two promise tasks fault and succeed in a controlled order | The race returns the failed task, the join stays pending until the other child completes, and the iterator yields the faulted task before the successful task. The final join faults |
| Ordered bounded transform | Two accepted items, with input 0 gated and input 1 reaching the end of its delegate first | An immediate post declines and an awaited send remains pending. Output arrives as 0, 1, 2 and removal of the first output permits another admission |
| Unordered bounded transform | Same capacity, degree, and gate, with ordered publication disabled | Output arrives as 1, 2, 0. Consuming 1 permits admission of 2 while 0 remains gated |
| Fault propagation | A transform accepts an input and faults while processing it. A link propagates completion to an action block | Source and sink completion report the injected fault. The sink consumes zero values |

The Release build completed with zero warnings or errors on SDK 11.0.101 and runtime 11.0.1 for Windows x64. The first run and ten repeat runs passed. The watchdog bounds unexpected waits. The framework FIFO check exercises public behavior without forcing a particular runtime-slot interleaving. The two Dataflow cases use gates to control available work, and their output observations check what crosses the public boundary. These are functional observations for the tested runtime. The examples supply no throughput, contention, or cross-platform measurements.
