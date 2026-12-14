# Chapter 29.2A handoff benchmark

[Benchmark source](../../src/chapters/handoff-benchmark/Program.cs). The project links to the [shared SPSC ring](../../src/shared/SpscRing.cs) used by the Chapter 34 telemetry project. Restore uses the checked-in package lock file. The reference run used SDK 10.0.401, runtime 10.0.12, BenchmarkDotNet 0.15.8, and Windows x64 build 26300. The timed methods write and read one integer on one thread. Setup verifies capacity and FIFO order before measurement. Each timed invocation ends with the handoff empty.

```powershell
dotnet restore src/chapters/handoff-benchmark --locked-mode
dotnet run --project src/chapters/handoff-benchmark -c Release -- --verify
dotnet run --project src/chapters/handoff-benchmark -c Release -- `
    --filter '*RoundTrip*' --job short --artifacts BenchmarkResults
```

Run `bench-20261213-01` produced the [summary](bench-20261213-01-summary.md), [machine-readable results](bench-20261213-01-summary.csv), and [individual measurements](bench-20261213-01-measurements.csv). Verify returned successfully before the run. The report’s elapsed means exclude construction and setup. The raw file includes warmup and overhead phases. The benchmark table derives its error from a small sample. It describes per-invocation work in an uncontended round trip; end-to-end latency, resource pressure, and concurrency need the separate experiments in Chapter 34.
