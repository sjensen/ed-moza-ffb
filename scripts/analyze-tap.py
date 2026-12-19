#!/usr/bin/env python3
"""Turn a tap.log capture into statistics and a cue-map draft.

Reads the text mirror written by EdMoza.Tap (one `ev seq=..` line per PostEvent) and reports,
per event id: how often it fires, how many game objects it touches, its typical inter-arrival
interval, and which time windows it occupies. Ids that run through the whole capture are
flagged as ambience; ids that appear in tight periodic bursts are flagged as candidates for a
firing loop.

Usage: analyze-tap.py <tap.log> [--json out.json]
"""
import json
import re
import statistics
import sys
from collections import defaultdict

LINE = re.compile(r"ev seq=(\d+) tick=(\d+) id=(\d+) obj=(\d+)")


def load(path):
    rows = []
    with open(path, encoding="utf-8", errors="ignore") as fh:
        for line in fh:
            m = LINE.search(line)
            if m:
                seq, tick, eid, obj = (int(x) for x in m.groups())
                rows.append((seq, tick, eid, obj))
    rows.sort(key=lambda r: r[0])
    return rows


def main(argv):
    if len(argv) < 2:
        print(__doc__)
        return 2
    rows = load(argv[1])
    if not rows:
        print("no events")
        return 1

    span_ms = rows[-1][1] - rows[0][1]
    by_id = defaultdict(list)
    for seq, tick, eid, obj in rows:
        by_id[eid].append((tick, obj))

    stats = []
    for eid, evts in by_id.items():
        ticks = sorted(t for t, _ in evts)
        gaps = [b - a for a, b in zip(ticks, ticks[1:])]
        positive = [g for g in gaps if g > 0]
        stats.append({
            "event_id": eid,
            "count": len(evts),
            "objects": len({o for _, o in evts}),
            "first_ms": ticks[0] - rows[0][1],
            "last_ms": ticks[-1] - rows[0][1],
            "median_gap_ms": int(statistics.median(positive)) if positive else 0,
            "coverage": round((ticks[-1] - ticks[0]) / span_ms, 3) if span_ms else 0,
        })

    stats.sort(key=lambda s: -s["count"])
    for s in stats:
        s["tag"] = (
            "ambience" if s["coverage"] > 0.8 and s["objects"] > 4
            else "periodic" if s["median_gap_ms"] and s["median_gap_ms"] < 400 and s["count"] > 5
            else "sparse"
        )

    result = {
        "source": argv[1],
        "events": len(rows),
        "span_ms": span_ms,
        "distinct_ids": len(stats),
        "ids": stats,
    }
    if "--json" in argv:
        out = argv[argv.index("--json") + 1]
        with open(out, "w", encoding="utf-8") as fh:
            json.dump(result, fh, indent=2)
        print(f"wrote {out}")

    print(f"{len(rows)} events, {len(stats)} ids, {span_ms/1000:.1f}s span")
    print(f"{'event_id':<12}{'n':>5}{'objs':>6}{'gap_ms':>8}{'cover':>7}  tag")
    for s in stats[:20]:
        print(f"{s['event_id']:<12}{s['count']:>5}{s['objects']:>6}"
              f"{s['median_gap_ms']:>8}{s['coverage']:>7.2f}  {s['tag']}")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
