# Chapter 39 process internals lab

The portable project was built in Release with .NET SDK 11.0.101 and C# 15 with zero warnings and zero errors. It ran against the .NET 11.0.1 runtime on Windows x64 and Ubuntu 24.04 Linux x64 in a local container. Three complete runs on each platform produced the checked observations below. The container used the Linux x64 runtime archive from official .NET release metadata with its SHA-512 digest verified.

```powershell
$project = 'src/chapters/process-internals/ProcessInternals.csproj'
dotnet run --project $project -c Release -- all
```

The program produces the same result lines on both platforms apart from the forced exit status.

```text
identity parent-static=99 child-static=7 separate-pids=true exit=23
identity argument='two words & a+b' environment=worker-A
pipes stdout-first=stalled child-exited=false
pipes recovery=started-stderr-drain
pipes concurrent-drains stdout=1048576 stderr=1048576 exit=0
lifetime wait=canceled child-exited=false
lifetime cooperative exit=0 signal=none
capture stdout='result:42' stderr='log:done' exit=7
```

| Run | Actual forced termination line |
| --- | --- |
| Windows x64 | `lifetime forced exit=-1 signal=none` |
| Ubuntu 24.04 Linux x64 | `lifetime forced exit=137 signal=SIGKILL` |

For the Windows `observe` run, the lab printed parent PID `34140` and child PID `11288`. The OS process record confirmed the parent relationship. `dotnet-stack` reported the child in `WindowsConsoleStream.WriteFileNative`, `StreamWriter.Write`, and `Program.RunChild`. The parent’s managed snapshot did not contain the suspended `CheckPipesAsync` method. Creating the release file started the stderr drain, completed the first child, and allowed the concurrent-drain comparison to run. The IDs and stack shape belong to this run.

In the Linux container’s `observe` run, `/proc/27/status` reported `Pid: 27`, `PPid: 8`, seven threads, and a sleeping state while the writer was held. Those IDs matched the lab’s `READY` line in that PID namespace. The sleeping state described the sampled task. The lab assertions and release established the pipe dependency and recovery.

## Runtime and language design review

- **API ownership.** The chapter separates `Process.WaitForExitAsync` from forced termination. The fixture proves that canceling the wait leaves the child alive. The tagged implementation and the same child’s later successful stop support the lifecycle explanation.
- **Public contract and implementation.** Platform-specific records, descriptor behavior, and the dedicated Linux parent-death launcher are described from the tagged implementation or OS documentation. The public surface and practical recommendation stay independent of private field layouts.
- **Capture configuration.** The review exercised the `ProcessStartInfo` overload of `RunAndCaptureTextAsync` and verified that both output redirection flags are required. The chapter calls out the flags and shows the separately captured values and exit status.
- **Progress and observability.** The original finite stall check was too short for live attachment. The `observe` mode provides a bounded window and proves the intended wait by capturing the child stack and observing both operations finish after release. The chapter separates kernel exit, pipe EOF, and protocol completion.
- **Compatibility.** The language and target framework are named independently. Cross-platform behavior claims refer to the checked Windows and Linux targets. The `KillOnParentExit` platform list follows the tagged reference assembly and implementation, including Linux and Android. The job-object and parent-death mechanisms are source walkthroughs rather than lab results.
