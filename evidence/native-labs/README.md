# Native scheduler tracing and NUMA placement

[Chapter 4 Windows ETW and WPA lab](windows-etw/README.md) includes the .NET worker, a public trace to open in Windows Performance Analyzer, and verified replay output.

These Linux labs extend Chapters 4 and 5. The small cross-platform chapter examples remain available in the academic companion. Run the commands here from the extracted companion root, then change to the native labs directory.

```bash
cd src/chapters/native-labs
```

## Chapter 4. Trace a .NET worker from sleep to switch-in

Build the probe with a .NET 11 SDK and analyze its trace with Python 3. The Linux kernel needs the `sched_wakeup` and `sched_switch` tracepoints and tracefs. Check the configured mount and tracepoint files before running the capture. If a Linux distribution has not mounted tracefs, use its documented tracefs setup in a lab environment. Access to create an instance and configure filters normally requires elevation.

On a Linux lab machine with tracefs support, use `mountpoint /sys/kernel/tracing` to check the existing mount. If that directory exists and tracefs has not been mounted, `sudo mount -t tracefs tracefs /sys/kernel/tracing` mounts it. The lab itself creates and removes only its own tracing instance.

```bash
out=$(mktemp -d)
dotnet build scheduler/SchedulerWorker.csproj -c Release -o "$out"
trace=$(mktemp)
sudo sh capture-scheduler.sh - "$(command -v dotnet)" \
  "$out/SchedulerWorker.dll" > "$trace"
python3 read-scheduler-trace.py "$trace"
```

The shell opens the output before elevation so your account owns the file. The script creates a temporary tracefs instance, limits its scheduler events to the lab thread, uses the `mono` clock, and removes the instance at exit. It uses stderr for status and stdout for the raw trace when the output argument is `-`.

The recorded kernel was WSL2 Linux 6.6.114.1 on x64. The Release build used SDK 11.0.101 with warnings treated as errors. The worker ran on .NET 11.0.1 inside an Ubuntu 24.04 userspace. Three captured and correlated runs are [trace 1](scheduler-wsl-1.trace), [trace 2](scheduler-wsl-2.trace), and [trace 3](scheduler-wsl-3.trace). The [reader output](scheduler-output.txt) includes timestamps and the measured intervals.

In WSL2, the worker’s process-visible TID and the TID shown by tracefs differed. The probe reads the native TID from the prefix of an identity marker before enabling its filters. Run 1 associates managed thread 4, visible TID 5195, and trace TID 8196. The parser requires a switch out in sleep state after the park request, a wakeup after application release, and at least one subsequent switch-in before the worker's marker. The earlier startup wakeup is outside this interval.

## Chapter 5. First-touch placement verified by page counts

The Linux C program needs a C11 compiler, sysfs, and procfs. It runs as an ordinary user. It first checks for two allowed nodes, each with an allowed CPU. Return code 77 means the topology required for the native experiment is unavailable to the process. The [single-node control](numa-single-node.txt) exercised that path.

```bash
cc -O2 -std=c11 -Wall -Wextra -Werror \
  numa-placement.c -o numa-placement
./numa-placement
```

The program creates a protected 32 MiB mapping, pins the initializer, and writes the measured mapping for the first time. It records the kernel's page counts before and after reading on each selected CPU. The read operation is a dependent pointer chase over a fixed permutation. It checks the CPU before and after the run and verifies that the final index is correct.

### Reproduce on a single-node host with QEMU

Use an x64 Linux environment with a C compiler and static libc, `cpio`, `gzip`, static BusyBox, and `qemu-system-x86_64`. On Ubuntu, the corresponding packages include `gcc`, `libc6-dev`, `cpio`, `gzip`, `busybox-static`, and `qemu-system-x86`. Provide a bootable Linux x64 kernel image that includes NUMA, initramfs, and serial console support. The captured setup used Ubuntu's `linux-image-6.8.0-155-generic` kernel extracted from its package and QEMU 8.2.2 with software CPU emulation.

If your Ubuntu environment has no suitable kernel image in `/boot`, download and extract an available generic kernel package. These commands use the package from the captured run. For a different package version, set `kernel_version` to that version's name.

```bash
kernel_version=6.8.0-155-generic
package="linux-image-$kernel_version"
apt download "$package"
kerneldir=$(mktemp -d)
dpkg-deb -x "${package}_"*.deb "$kerneldir"
kernel="$kerneldir/boot/vmlinuz-$kernel_version"
```

If you already have an x64 kernel image, set `kernel` to its path instead.

```bash
sh run-numa-guest.sh "$kernel" "$(command -v busybox)" > numa-guest.log
sed -n '/=== BOOK NUMA LAB START ===/,/=== BOOK NUMA LAB EXIT/p' \
  numa-guest.log
```

The launcher gives an isolated guest two virtual CPUs and two memory domains, with 256 MiB per node. It uses a temporary initramfs and no network. The guest has automatic NUMA balancing disabled for this fixture. The [recorded output](numa-qemu.txt) shows that an initialization on CPU 0 placed all 8,192 pages on node 0 and an initialization on CPU 1 placed all 8,192 pages on node 1. Switching reader CPUs left the observed page counts unchanged. These are actual Linux guest placement observations. The emulated run's timings are local to that experiment and do not quantify a physical socket penalty.

## Chapter 4 thread priority labs

[Windows and Linux thread priority experiments](thread-priority/README.md) include scheduler-state samples, ETW replay, and a recorded Linux scheduler trace.
