# Memory ordering and C# lock-lowering labs

Run these commands from the companion root using .NET SDK 11.0.101 or a compatible .NET 11 SDK.

```powershell
$project = 'src/chapters/memory-and-locks'
dotnet run --project $project -c Release -- memory 100000
dotnet run --project $project -c Release -- lock
dotnet build $project -c Release -p:BookErasedLockDiagnostic=true `
  -warnaserror:CS9216
```

The last build should fail. [Store-buffering source](../src/chapters/memory-and-locks/StoreBuffering.cs) and [lock-lowering source](../src/chapters/memory-and-locks/LockLowering.cs).

## Store buffering

The Release build targeted .NET 11 with C# 15 and warnings treated as errors. The results below are from Windows x64 build 26300 with SDK 11.0.101 and runtime 11.0.1. Each row contains all 100,000 trials for one mode. A two-character result gives the left thread’s load followed by the right thread’s load.

| Run | Mode | 00 | 01 | 10 | 11 |
| --- | --- | ---: | ---: | ---: | ---: |
| 1 | Ordinary | 5,708 | 47,673 | 46,617 | 2 |
| 1 | AcquireRelease | 13,891 | 42,519 | 43,575 | 15 |
| 1 | FullFence | 0 | 50,684 | 43,502 | 5,814 |
| 2 | Ordinary | 6,866 | 47,032 | 46,094 | 8 |
| 2 | AcquireRelease | 7,730 | 46,550 | 45,709 | 11 |
| 2 | FullFence | 0 | 49,580 | 45,948 | 4,472 |
| 3 | Ordinary | 13,075 | 42,278 | 44,618 | 29 |
| 3 | AcquireRelease | 13,689 | 42,547 | 43,754 | 10 |
| 3 | FullFence | 0 | 46,744 | 45,169 | 8,087 |

The same framework-dependent build was run on Ubuntu 24.04.5 Linux x64 and in an Ubuntu 24.04.5 Arm64 userspace under QEMU 8.2.2 on the x64 host. Both used the corresponding .NET 11.0.1 runtime. The Arm64 runtime archive was checked against its published SHA-512. The guest identified the process architecture as `Arm64`.

| Environment | Mode | 00 | 01 | 10 | 11 |
| --- | --- | ---: | ---: | ---: | ---: |
| Linux x64 | Ordinary | 7,426 | 46,558 | 46,013 | 3 |
| Linux x64 | AcquireRelease | 3,491 | 49,124 | 47,368 | 17 |
| Linux x64 | FullFence | 0 | 49,420 | 48,330 | 2,250 |
| Emulated Linux Arm64 | Ordinary | 2,651 | 50,969 | 46,378 | 2 |
| Emulated Linux Arm64 | AcquireRelease | 147 | 49,691 | 50,160 | 2 |
| Emulated Linux Arm64 | FullFence | 0 | 49,205 | 50,757 | 38 |

The counts are observations from these environments. The source-level argument in Chapter 6 explains why the last mode excludes `00`. Use the reproduction command on an Arm64 host with a native .NET SDK to collect hardware observations.

## Typed Lock and object Monitor

With a former `Lock` value passed through a parameter of type `object`, the second thread entered the monitor for the same object while the first held the typed lock.

```text
typed gate held: second thread denied by typed Lock and admitted by object Monitor
typed gate acquired again after release
```

The opt-in compilation enabled the direct cast control and failed with error `CS9216`. The ordinary lab compiled with zero warnings and ran to completion.
