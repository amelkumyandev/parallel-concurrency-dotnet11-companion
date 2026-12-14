#!/bin/sh
set -eu

if [ "$#" -lt 2 ]; then
    echo 'Usage: sh capture-scheduler.sh trace.txt /path/to/dotnet /path/to/SchedulerWorker.dll' >&2
    exit 2
fi

output=$1
shift
base=${TRACEFS:-/sys/kernel/tracing}
if [ ! -d "$base/instances" ]; then
    echo "Tracefs instances are unavailable at $base. Check the mounted tracefs and kernel support." >&2
    exit 1
fi
if [ "$output" != '-' ] && { [ -e "$output" ] || [ -L "$output" ]; }; then
    echo "Choose a new trace output path: $output" >&2
    exit 1
fi

umask 077
i=$base/instances/book-scheduler-$$
mkdir "$i"
cleanup() {
    printf '0\n' > "$i/tracing_on" 2>/dev/null || :
    printf '0\n' > "$i/events/sched/sched_switch/enable" 2>/dev/null || :
    printf '0\n' > "$i/events/sched/sched_wakeup/enable" 2>/dev/null || :
    rmdir "$i" || :
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
printf '0\n' > "$i/tracing_on"
printf 'mono\n' > "$i/trace_clock"
printf '64\n' > "$i/buffer_size_kb"
: > "$i/trace"
"$@" "$i" >&2
if [ "$output" = '-' ]; then
    cat "$i/trace"
else
    (set -C; cat "$i/trace" > "$output")
    printf 'Saved raw trace to %s\n' "$output" >&2
fi
