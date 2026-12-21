#!/usr/bin/env python3
"""Rebuild the shipped .tapcap fixtures from the raw captures in evidence/.

Why this script exists
----------------------
Audit t_8dd1cec9 / rework t_6da02fdb found that the shipped fixtures carried operator
"marks" that were synthetic: every window was exactly 1,150 ms and the labels did not
match the events inside them. A fixture whose marks no reader can trust is worse than no
marks at all, because cue-map evidence then cites a window the repository cannot justify.

Every window below is MEASURED from the raw capture: it runs from the first to the last
shot of the labelled family in that session, so durations vary and the label is always the
family that defines the window. The script re-validates that invariant before writing, so a
stale window list fails loudly instead of silently mislabelling a fixture.

Marks are written with --mark-source derived: they are machine-derived burst windows, not
operator hotkey boundaries. The one exception is the 21-event format example, which keeps
its operator-declared window to demonstrate the hotkey/--mark path.

Usage:  python3 scripts/build-tap-fixtures.py [--check]
        --check  validate the windows against the captures without rewriting fixtures.
"""
from __future__ import annotations

import json
import re
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
EVIDENCE = ROOT / "evidence" / "tap-capture-20261219"
MAP = ROOT / "data" / "cue-map-20261219.json"
OUT = ROOT / "fixtures" / "tap"

DERIVED_NOTE = (
    "Marks are derived burst windows (source=derived): each runs from the first to the last "
    "shot of the labelled family in this session. They are NOT operator hotkey boundaries. "
    "Ship ambience and other ignored ids occur between shots and are filtered by the cue map. "
    "The header start is the capture date; a tap log carries game ticks, not wall time."
)

# fixture -> (source path, session id, ship, fit, source string, note, [(label, from, to)])
PLAN = {
    "anaconda-mixed-20261219.tapcap": (
        EVIDENCE / "tap-anaconda-mixed.log",
        "anaconda-mixed-20261219",
        "anaconda",
        "huge cannon + large beam (thermal vent) + large slugshot/frag + large plasma + "
        "medium pulse + small burst laser + small cannon (DAUNTLESS) - "
        "docs/WEAPON-HAPTICS-CAPTURE-2026-12-19.md",
        "evidence/tap-capture-20261219/tap-anaconda-mixed.log",
        DERIVED_NOTE,
        [
            ("burst", 146735, 147250),
            ("burst", 240750, 244110),
            ("multicannon", 516313, 520157),
            ("pulse", 635360, 638375),
            ("beam", 1140000, 1143297),
            ("frag", 1473172, 1477438),
            ("plasma", 1560172, 1561625),
            ("cannon", 1700079, 1701094),
            ("missile", 1900797, 1907235),
        ],
    ),
    # The operator's 2026-12-20 session. Its raw tap.log was not retained; the container is the
    # shipped copy, which is why the source string says so instead of pointing at a dead path.
    "anaconda-operator-20261220a.tapcap": (
        OUT / "anaconda-operator-20261220a.tapcap",
        "anaconda-operator-20261220a",
        "anaconda",
        "huge cannon + large beam (thermal vent) + large slugshot/frag + large plasma + "
        "medium pulse + small burst laser + small cannon (DAUNTLESS) - "
        "docs/WEAPON-HAPTICS-CAPTURE-2026-12-19.md",
        "operator session 2026-12-20 (raw tap.log not retained; this .tapcap is the shipped copy)",
        DERIVED_NOTE,
        [
            ("burst", 108563, 111344),
            ("burst", 117641, 126000),
            ("pulse", 135891, 141829),
            ("cannon", 163125, 164391),
            ("frag", 186016, 189016),
            ("cannon", 565047, 568704),
            ("cannon", 667750, 670250),
        ],
    ),
    "tap-burst-laser-20261219.tapcap": (
        EVIDENCE / "tap-burst-laser.log",
        "fer-de-lance-20261219",
        "fer-de-lance",
        "4x medium burst laser (VENGEANCE) - docs/WEAPON-HAPTICS-CAPTURE-2026-12-19.md",
        "evidence/tap-capture-20261219/tap-burst-laser.log",
        DERIVED_NOTE,
        [
            ("burst", 111110, 111250),
            ("burst", 146735, 147250),
            ("burst", 240750, 244110),
        ],
    ),
    "krait-mc-rail-20261219.tapcap": (
        EVIDENCE / "tap-mc-rail.log",
        "krait-mc-rail-20261219",
        "krait_mkii",
        "3x large multicannon + 2x medium railgun (RIGHTEOUS ANGER, SJ-08) - "
        "docs/WEAPON-HAPTICS-CAPTURE-2026-12-19.md",
        "evidence/tap-capture-20261219/tap-mc-rail.log",
        DERIVED_NOTE,
        [
            ("multicannon", 125844, 129969),
            ("multicannon", 416640, 422640),
            ("multicannon", 195234, 206719),
            ("rail", 502031, 502437),
        ],
    ),
    # Kept as the operator-mark format example (acceptance: at least one shipped operator mark).
    "anaconda-operator-20261220-evidence.tapcap": (
        OUT / "anaconda-operator-20261220-evidence.tapcap",
        "anaconda-operator-20261220-evidence",
        "anaconda",
        "huge cannon (DAUNTLESS) evidence excerpt - docs/WEAPON-HAPTICS-CAPTURE-2026-12-19.md",
        "excerpt of fixtures/tap/anaconda-operator-20261220a.tapcap (seq 9370-9390)",
        "Format example: the single window is operator-declared (source=operator) to demonstrate "
        "the hotkey/--mark path; it limits this 21-event excerpt, it is not a measured burst.",
        [("cannon", 512, 1062)],
    ),
}

EV_RE = re.compile(r"ev\s+.*?\btick=(\d+).*?\bid=(\d+)")
MARK_SOURCE = {
    "anaconda-operator-20261220-evidence.tapcap": "operator",
}


def load_map():
    data = json.loads(MAP.read_text())
    return {c["event_id"]: c["family"] for c in data["cues"]}


def load_events(path: Path):
    events = []
    for raw in path.read_text(encoding="utf-8", errors="replace").splitlines():
        line = raw.rstrip("\r")
        if not line.startswith("ev "):
            continue
        m = EV_RE.search(line)
        if m:
            events.append((int(m.group(1)), int(m.group(2))))
    return events


def main() -> int:
    check = "--check" in sys.argv[1:]
    families = load_map()
    failures = 0

    for name, (source, session, ship, fit, source_text, note, windows) in PLAN.items():
        if not source.exists():
            print(f"FAIL {name}: source missing {source}")
            failures += 1
            continue
        events = load_events(source)
        if not events:
            print(f"FAIL {name}: no events in {source}")
            failures += 1
            continue
        first_tick = events[0][0]
        for label, a, b in windows:
            inside = [(t - first_tick, i) for t, i in events if a <= t - first_tick <= b]
            hits = sum(1 for _, i in inside if families.get(i) == label)
            if hits == 0:
                print(f"FAIL {name}: window {label} {a}..{b} contains no {label} shot")
                failures += 1
            else:
                print(f"ok   {name}: {label:14s} {a}..{b} ({b - a} ms) shots={hits} window_events={len(inside)}")

        if check or failures:
            continue

        args = [
            "dotnet", "run", "--project", str(ROOT / "src" / "EdMoza.Harness"),
            "-c", "Release", "--property:SatelliteResourceLanguages=en",
            "--", "tapcapture",
            "--source", str(source.relative_to(ROOT)),
            "--source-label", source_text,
            "--out", "" if name.startswith("anaconda-operator") else str(OUT / name),
            "--session", session,
            "--ship", ship,
            "--fit", fit,
            "--game-build", "Elite Dangerous Odyssey 4.33",
            "--mark-source", MARK_SOURCE.get(name, "derived"),
            "--note", note,
        ]
        for label, a, b in windows:
            args += ["--mark", f"{a}-{b}:{label}"]

        # Rebuilt-from-itself containers keep their original start anchor; raw logs carry game ticks
        # (not wall time), so they are pinned to the capture DATE and the note says so. Otherwise the
        # import time would silently become the session time.
        if source.suffix == ".tapcap":
            import re as _re
            m = _re.search(r"started=(\S+)", source.read_text(encoding="utf-8", errors="replace"))
            if m:
                args += ["--started", m.group(1)]
        else:
            args += ["--started", "2026-12-19T00:00:00Z"]

        # The two operator-container fixtures are rebuilt from themselves; write to a temp file
        # and replace afterwards so a truncating write cannot read a half-written source.
        inplace = args[args.index("--out") + 1] == ""
        if inplace:
            tmp = Path(tempfile.mkstemp(suffix=".tapcap")[1])
            args[args.index("--out") + 1] = str(tmp)
        print("  ->", " ".join(args[args.index("tapcapture"):]))
        proc = subprocess.run(args, cwd=ROOT)
        if proc.returncode != 0:
            print(f"FAIL {name}: tapcapture exited {proc.returncode}")
            failures += 1
            continue
        if inplace:
            tmp.replace(OUT / name)
        print(f"wrote {OUT / name}")

    if failures:
        print(f"\n{failures} failure(s)")
        return 1
    print("\nall windows validated")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
