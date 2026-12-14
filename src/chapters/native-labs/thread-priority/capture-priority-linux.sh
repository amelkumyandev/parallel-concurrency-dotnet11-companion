#!/bin/sh
set -eu

if [ "$#" -ne 2 ]; then
    echo "Usage: sh capture-priority-linux.sh OUTPUT_TRACE PATH_TO_BINARY" >&2
    exit 2
fi
output=$1
binary=$2
base=${TRACEFS:-/sys/kernel/tracing}
if [ ! -d "$base/instances" ]; then
    echo "Mount tracefs and provide authorized access to $base/instances." >&2
    exit 1
fi
if [ -e "$output" ] || [ -L "$output" ]; then
    echo "Choose a new output trace path." >&2
    exit 1
fi
umask 077
instance="$base/instances/book-priority-$$"
mkdir "$instance"
cleanup() {
    echo 0 > "$instance/tracing_on" 2>/dev/null || :
    echo 0 > "$instance/events/sched/sched_switch/enable" 2>/dev/null || :
    echo 0 > "$instance/events/sched/sched_wakeup/enable" 2>/dev/null || :
    rmdir "$instance"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
echo 0 > "$instance/tracing_on"
echo mono > "$instance/trace_clock"
echo 64 > "$instance/buffer_size_kb"
"$binary" "$instance"
(set -C; cat "$instance/trace" > "$output")
echo "Saved the filtered kernel trace."
