"""Acceptance tests (PRD T1): fixture-based parsing.

These directly exercise the three fixture families committed under
``fixtures/``: valid, rotated, and malformed journal files.  They run on any
machine with no ED install and no hardware (PRD 11.1 T1).
"""

import json
from pathlib import Path

from edjournal.parser import parse_line_iter
from edjournal.reader import JournalReader

FIXTURES = Path(__file__).parent.parent / "fixtures"


class TestValidFixture:
    def test_all_lines_parse(self):
        path = FIXTURES / "valid" / "Journal.2026-09-22T100000.01.log"
        events = list(parse_line_iter(path.read_text(encoding="utf-8"),
                                      source=str(path)))
        assert [e.event for e in events] == [
            "Fileheader", "StartJump", "FSDJump", "SupercruiseEntry",
            "HullDamage", "UnderAttack", "Docked", "Music",
        ]
        # every parsed entry round-trips as valid JSON with an event field
        for ev in events:
            assert isinstance(ev.entry["event"], str)
            json.dumps(ev.entry)

    def test_reader_on_valid_fixture(self):
        reader = JournalReader(FIXTURES / "valid", poll_interval=0.01)
        got = []
        reader.subscribe(got.append)
        reader.read_while(lambda: len(got) >= 8)
        assert len(got) == 8


class TestRotatedFixture:
    def test_two_session_files_both_readable_by_parser(self):
        # Each session file is independently parseable.
        counts = []
        for name in ("Journal.2026-09-22T080000.01.log",
                     "Journal.2026-09-22T090000.02.log"):
            path = FIXTURES / "rotated" / name
            events = list(parse_line_iter(path.read_text(encoding="utf-8"),
                                          source=str(path)))
            assert events, name
            counts.append(len(events))
        # The second (newer) session has its own Fileheader start.
        assert counts[1] >= 1

    def test_rotated_fixture_tails_newest_session(self):
        reader = JournalReader(FIXTURES / "rotated", poll_interval=0.01)
        got = []
        reader.subscribe(got.append)
        reader.read_while(lambda: len(got) >= 5)  # newest session has 5 events
        events = [e.event for e in got]
        # The reader follows the newest session file (the .02 session).
        assert "Fileheader" in events
        assert "Docked" in events
        assert events == ["Fileheader", "StartJump", "FSDJump",
                          "UnderAttack", "Docked"]


class TestMalformedFixture:
    def test_malformed_lines_skipped(self):
        path = FIXTURES / "malformed" / "Journal.2026-09-22T070000.01.log"
        events = list(parse_line_iter(path.read_text(encoding="utf-8"),
                                      source=str(path)))
        # Garbage / non-object / missing-event lines are dropped; the valid
        # events survive in order.
        assert [e.event for e in events] == [
            "Fileheader", "StartJump", "FSDJump", "HullDamage", "Docked",
        ]

    def test_malformed_fixture_reader_skips(self):
        reader = JournalReader(FIXTURES / "malformed", poll_interval=0.01)
        got = []
        reader.subscribe(got.append)
        reader.read_while(lambda: len(got) >= 5)
        assert len(got) == 5