"""Correlate one lab wakeup and switch-in using one native thread ID."""
import re
import sys
from decimal import Decimal
from pathlib import Path


EVENT = re.compile(r"^\s*.+?-(\d+)\s+\[(\d+)\]\s+\S+\s+(\d+\.\d+):\s+(\w+):\s*(.*)")
MARKER = re.compile(r"book_scheduler ([a-z-]+) tid=(\d+)")


def read_rows(path):
    rows = []
    for line in path.read_text(encoding="utf-8").splitlines():
        event = EVENT.search(line)
        if event:
            actor, cpu, time, kind, payload = event.groups()
            rows.append((Decimal(time), int(cpu), kind, payload, actor))
    return rows


def only(rows, description):
    if len(rows) != 1:
        raise ValueError(f"expected one {description}, found {len(rows)}")
    return rows[0]


def correlate(rows):
    marks = {}
    tids = set()
    for row in rows:
        if row[2] == "tracing_mark_write":
            match = MARKER.fullmatch(row[3])
            if match:
                label, tid = match.groups()
                marks.setdefault(label, []).append(row)
                tids.add(tid)
    visible_tid, = tids
    identity = only(marks.get("identity", []), "identity marker")
    tid = identity[4]
    park = only(marks.get("park-request", []), "park request")
    signal = only(marks.get("application-release", []), "application release")
    resumed = only(marks.get("worker-resumed", []), "worker boundary")
    if park[4] != tid or resumed[4] != tid:
        raise ValueError("worker markers have different trace thread IDs")
    sleeps = [r for r in rows if park[0] <= r[0] < signal[0] and r[2] == "sched_switch"
              and re.search(rf"\bprev_pid={tid}\b.*\bprev_state=S\b", r[3])]
    went_to_sleep = only(sleeps, "sleeping switch-out")
    wakes = [r for r in rows if signal[0] <= r[0] <= resumed[0] and r[2] == "sched_wakeup"
             and re.search(rf"\bpid={tid}\b", r[3])]
    wake = only(wakes, "worker wakeup")
    switches = [r for r in rows if wake[0] <= r[0] <= resumed[0] and r[2] == "sched_switch"
                and re.search(rf"\bnext_pid={tid}\b", r[3])]
    if not switches:
        raise ValueError("missing first worker switch-in")
    run = min(switches)
    print(f"worker process-visible tid={visible_tid}, trace tid={tid}")
    for label, (time, cpu, *_rest) in [
        ("switch out S", went_to_sleep), ("application release", signal),
        ("kernel wakeup", wake), ("first switch in", run), ("worker marker", resumed)
    ]:
        print(f"{time} s  cpu={cpu}  {label}  tid={tid}")
    for name, earlier, later in [
        ("parked before release", went_to_sleep, signal),
        ("release to eligible", signal, wake),
        ("runnable to first CPU", wake, run),
        ("first CPU to worker marker", run, resumed)
    ]:
        us = (later[0] - earlier[0]) * 1000000
        print(f"{name}: {us:.3f} us")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("Usage: python3 read-scheduler-trace.py trace.txt")
    try:
        correlate(read_rows(Path(sys.argv[1])))
    except (ValueError, OSError) as error:
        raise SystemExit(f"Cannot correlate this capture: {error}") from error
