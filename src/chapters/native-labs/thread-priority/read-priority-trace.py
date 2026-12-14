"""Extract the important events from capture-priority-linux.sh."""
import argparse
import re
import sys
from decimal import Decimal
from pathlib import Path

HEADER = re.compile(r"\[(\d+)\]\s+\S+\s+(\d+\.\d+): (\w+): (.*)")
MARK = re.compile(r"book_priority (\S+) name=(\S+) tid=(\d+) nice=(-?\d+) cpu=(\d+)")
SWITCH = re.compile(
    r"prev_comm=(.*?) prev_pid=(\d+) prev_prio=(-?\d+) prev_state=(\S+)"
    r" ==> next_comm=(.*?) next_pid=(\d+) next_prio=(-?\d+)"
)
WAKE = re.compile(r"comm=(.*?) pid=(\d+) prio=(-?\d+) target_cpu=(\d+)")


def summarize(raw):
    switches, wakes, marks = [], [], []
    for line in raw.splitlines():
        header = HEADER.search(line)
        if not header:
            continue
        cpu, time, event, payload = header.groups()
        time, cpu = Decimal(time), int(cpu)
        if event == "sched_switch" and (match := SWITCH.fullmatch(payload)):
            switches.append((time, cpu, *match.groups()))
        if event == "sched_wakeup" and (match := WAKE.fullmatch(payload)):
            wakes.append((time, cpu, *match.groups()))
        if event == "tracing_mark_write" and (match := MARK.fullmatch(payload)):
            marks.append((time, cpu, *match.groups()))

    def needed(rows, description):
        for row in rows:
            return row
        raise ValueError(f"Missing {description}. Check the raw trace or repeat the capture.")

    def identity(phase, label):
        _, _, _, name, local_id, nice, cpu = needed(
            (mark for mark in marks if mark[2] == phase), phase
        )
        trace_ids = {row[3] for row in switches if row[2] == name}
        trace_ids |= {row[7] for row in switches if row[6] == name}
        if len(trace_ids) != 1:
            raise ValueError(f"Cannot identify a unique scheduler TID for {name}.")
        trace_id = trace_ids.pop()
        print(f"{label} {name}: app TID={local_id}, trace TID={trace_id}, nice={int(nice):+d}")
        return trace_id, int(cpu)

    low, worker_cpu = identity("identity-low", "L")
    high, high_cpu = identity("identity-high", "H")
    if worker_cpu != high_cpu or low == high:
        raise ValueError("Expected two different workers sharing one logical CPU.")

    opened = needed((row for row in marks if row[2] == "open-high"), "H gate marker")
    parked = needed((row for row in marks if row[2] == "park" and row[3] == opened[3]),
                    "H park marker")
    wake = needed((row for row in wakes if row[3] == high and row[0] >= opened[0]), "H wakeup")
    on_cpu = [row for row in switches if row[1] == worker_cpu]
    sleeping = needed(reversed([row for row in on_cpu
                                if row[3] == high and row[5] == "S" and row[0] < opened[0]]),
                      "H sleeping before the gate opens")
    low_in = needed((row for row in on_cpu if row[7] == low and sleeping[0] <= row[0] < opened[0]),
                    "L running before the gate opens")
    high_in = needed((row for row in on_cpu if row[7] == high and row[0] >= wake[0]), "H dispatch")
    high_later = next((row for row in on_cpu if row[3] == high and row[7] == low
                       and row[5] in {"R", "R+"} and high_in[0] < row[0] < parked[0]), None)
    final_wait = needed((row for row in on_cpu if row[3] == high and row[5] == "S"
                         and row[0] >= parked[0]), "H sleeping after the park marker")

    labels = {low: "L", high: "H", "0": "idle"}

    def describe(tid, name, priority):
        return f"{labels.get(tid, name)}({tid}) p={priority}"

    def show_switch(row):
        time, cpu, old_name, old, old_pri, state, new_name, new, new_pri = row
        print(f"{time} CPU{cpu} switch {describe(old, old_name, old_pri)} {state}"
              f" -> {describe(new, new_name, new_pri)}")

    def show_marker(row):
        time, cpu, phase, *_ = row
        print(f"{time} CPU{cpu} marker {phase}")

    print("Selected kernel rows, time in trace seconds:")
    show_switch(sleeping)
    show_switch(low_in)
    show_marker(opened)
    print(f"{wake[0]} CPU{wake[1]} wake H({high}) p={wake[4]} target=CPU{int(wake[5])}")
    show_switch(high_in)
    if high_later:
        show_switch(high_later)
    show_marker(parked)
    show_switch(final_wait)
    print(f"H wake-to-dispatch: {(high_in[0] - wake[0]) * 1000000:.0f} us")
    if high_in[3] == low and high_in[5] in {"R", "R+"}:
        print("The first H dispatch took the CPU from runnable L.")
    else:
        print("The first H dispatch did not capture a direct handoff from runnable L.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("trace", help="ftrace text file, or - for stdin")
    args = parser.parse_args()
    try:
        raw = sys.stdin.read() if args.trace == "-" else Path(args.trace).read_text(encoding="utf-8")
        summarize(raw)
    except (OSError, ValueError) as error:
        parser.exit(1, f"{error}\n")


if __name__ == "__main__":
    main()

