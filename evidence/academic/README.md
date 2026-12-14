# Academic extension labs

The project under `src/chapters/advanced-labs` extends the original companion. It retains the smaller chapter fixtures and gives every chapter a numbered experiment. Run from the extracted companion root with a .NET 11 SDK.

```powershell
$project = 'src/chapters/advanced-labs'
dotnet run --project $project -c Release -- all
dotnet run --project $project -c Release -- 19
```

The first invocation restores the pinned Microsoft.Data.Sqlite and Microsoft.ML.OnnxRuntime dependencies from NuGet. The executable uses local loopback, local child processes, and private temporary files. The ONNX graph in the project is a generated FP32 multiplication by the scalar 2, with a variable-length input. Its structure and coefficient are fixed, with no external weights or training dataset. It is a functional CPU-provider fixture.

| Chapters | Companion implementation | Main evidence |
| --- | --- | --- |
| 1–9 | [Foundations](../../src/chapters/advanced-labs/Foundations.cs) | Commit identity, scheduling proofs and models, native scheduler statistics on Linux when available, an elastic ThreadPool comparison, and a loopback receive |
| 10–18 | [Coordination](../../src/chapters/advanced-labs/Coordination.cs) | Monitor and barrier state, scheduler inlining, reusable awaitables, cancellation races, prefix scan, and generation-aware cache eviction |
| 19–26 | [Structures](../../src/chapters/advanced-labs/Structures.cs) | Tagged table observation, CAS outcomes, reclamation models, channel dispositions, partial frames, memory retention, and SIMD |
| 27–33 | [Evidence](../../src/chapters/advanced-labs/Evidence.cs) | Enumerated schedules, executable temporal model, fresh process timing blocks, active dispatch observations, feedback model, and SQLite restart controls |
| 34–39 | [Capstones](../../src/chapters/advanced-labs/Capstones.cs) | Shutdown and batch cleanup, attempt ownership, ONNX CPU provider, policy reversal, differential checks, and descendant stream lifetime |

The captured runs are [Windows x64](windows-all.txt) and [Ubuntu Linux x64](linux-all.txt) on .NET 11.0.1, Release, built with SDK 11.0.101. The Linux run used an Ubuntu 24.04 container, with .NET shared frameworks checked against Microsoft release metadata. Logical tick examples and finite state models are labeled in the chapters. Timing samples document their recorded hosts and workload boundaries.

## Chapter 26 native listing

With SDK 11 selected, run a fresh process with method-specific disassembly enabled. The captured [native listing](simd-jit.txt) used Windows x64. The observed body uses `vpaddd` on a YMM register and the final remainder uses scalar `add`. A different host or runtime may emit a different sequence.

```powershell
$env:DOTNET_TieredCompilation = '0'
$env:DOTNET_JitDisasm = 'Labs:SimdSum'
dotnet run --project src/chapters/advanced-labs -c Release -- 26
```

## Chapter 28 model checker

Download the TLA+ tools JAR from the [official releases](https://github.com/tlaplus/tlaplus/releases/tag/v1.8.0), select a Java runtime, and set `$tlc` to the full path of the JAR. Run each configuration from the formal-model directory.

```powershell
Push-Location src/chapters/advanced-labs/formal
java -cp $tlc tlc2.TLC -workers 1 -config Good.cfg Admission.tla
java -cp $tlc tlc2.TLC -workers 1 -config Broken.cfg Admission.tla
Pop-Location
```

The [repaired run](tlc-good.txt) found 11 distinct states with no error. The [negative control](tlc-broken.txt) failed the stopped-state invariant with the trace CheckOpen, Close, Stop, Admit. The check covers the small model and its stated fairness assumptions.

## Chapter 29 measurements and figure

Use [29-measurements.csv](29-measurements.csv) to reproduce Figure 29.1. Install Pillow in your Python environment to run the supplied plotting script.

```powershell
python evidence/academic/plot_measured_blocks.py `
  evidence/academic/29-measurements.csv 29-measurements.png
```

Chapter 29 prints fresh CSV rows and an exploratory interval from the matched timing blocks. The interval summarizes the observed host configuration and experiment. Separate launches reduce process-level dependence while other host conditions can still affect the run sequence.

## Chapter 38 version matrix

Supply full paths to a .NET 10 executable and a separate .NET 11 executable. The script builds with the stated target and language versions, runs the same net10.0 binary through both runtime versions using explicit roll-forward, and restores the original process environment.

```powershell
& src/chapters/advanced-labs/matrix/Run-Matrix.ps1 `
  -Sdk10 $dotnet10 -Sdk11 $dotnet11
```

The [captured matrix](upgrade-matrix.txt) includes the build configuration, effective runtime, generated IL hash, and both async outcome checks.
