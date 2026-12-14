# Chapter 34 telemetry load qualification

Run at the companion root with .NET SDK 11.0.101 or a compatible .NET 11 SDK.

```powershell
dotnet run --project src/projects/telemetry -c Release -- --load
```

[Load profile source](../src/projects/telemetry/TelemetryLoad.cs). The ordinary console entry point still runs the smaller admission and event-path fixtures.

## Contract and inputs

- One producer, one asynchronous sink, 64 buffered items, and at most one item owned by the sink. A 1,024-byte payload is allocated only on admission, so the offered-but-rejected items never consume the test's payload budget.
- Steady offers 64 single items with a requested 40 ms delay between turns. Overload offers eight items on each of 80 turns with a requested 20 ms delay. The sink's first write is held for the first 15 turns. A 20-turn recovery period offers one item per requested 40 ms.
- Each eligible write delays for a requested 20 ms. The accepted item at ID 11 reaches the simulated failed disposition in both profiles. There is one sink and no external broker, service, storage acknowledgement, or durable commitment.
- The ID ledger tracks admission separately from terminal outcomes. The harness checks that every offered ID was rejected or accepted, every accepted ID was dequeued and settled exactly once, and the queue and in-flight ownership counters reached zero.
- Queue age runs from acceptance to dequeue. The store rate counts successful stores over total elapsed profile time, including drain. Measuring deadline goodput requires recording end-to-end completion and checking each success against a deadline. Drain runs from intake close to the worker's return. Peak payload counts owned payload bytes and excludes metadata and other GC memory.
- The fixture goals are zero rejection, p95 queue age at most 200 ms, and drain at most 2,000 ms. A run may violate these performance goals and still pass the hard correctness assertions, as the intended overload profile does.

## Captured runs

Windows x64 build 26300, SDK 11.0.101, runtime 11.0.1. The Release build passed with warnings treated as errors. The raw captures are [20261213-01](telemetry-load/20261213-01.txt), [20261213-02](telemetry-load/20261213-02.txt), and [20261213-03](telemetry-load/20261213-03.txt). Chapter 34 uses `20261213-02` for both its CSV and comparison table. Timing is in milliseconds and rate is in successful stores per second.

```csv
run,profile,offered,accepted,rejected,stored,failed,peak_payload_bytes,p95_queue_ms,max_queue_ms,drain_ms,stored_per_second,within_fixture_goals
20261213-01,steady,64,64,0,63,1,1024,0.1,27.4,2.6,20.7,True
20261213-01,bursts-pause-recovery,660,148,512,147,1,66560,2043.2,2230.2,1664.2,28.8,False
20261213-02,steady,64,64,0,63,1,1024,0.1,11.4,2.5,20.8,True
20261213-02,bursts-pause-recovery,660,148,512,147,1,66560,2029.8,2218.5,1660.3,28.9,False
20261213-03,steady,64,64,0,63,1,1024,0.1,9.6,1.5,20.8,True
20261213-03,bursts-pause-recovery,660,148,512,147,1,66560,2042.5,2232.4,1662.6,28.7,False
```

The load shape deliberately creates backpressure, meaning the slower sink restricts how quickly the producer's offers can be accepted. Queue age increased while the byte budget held. The finite profiles and simulated delay support repeatable local qualification. Production capacity and the latency of an external sink require measurements on that deployment.
