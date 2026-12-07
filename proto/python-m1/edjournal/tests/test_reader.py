from pathlib import Path

import pytest

from edjournal.reader import JournalReader
from edjournal.models import JournalEvent

FIXTURES = Path(__file__).parent.parent / "fixtures"


def _write(p: Path, text: str) -> None:
    with open(p, "w", encoding="utf-8", newline="") as fh:
        fh.write(text)


class TestReaderValid:
    def test_emits_all_valid_events(self):
        reader = JournalReader(FIXTURES / "valid", poll_interval=0.01)
        got, names = [], []

        def stop():
            return len(names) >= 8

        reader.subscribe(got.append)
        reader.subscribe(lambda ev: names.append(ev.event))
        reader.read_while(stop)

        assert names == [
            "Fileheader", "StartJump", "FSDJump", "SupercruiseEntry",
            "HullDamage", "UnderAttack", "Docked", "Music",
        ]
        assert all(isinstance(e, JournalEvent) for e in got)
        assert all(e.source for e in got)

    def test_line_numbers_are_sequential(self):
        reader = JournalReader(FIXTURES / "valid", poll_interval=0.01)
        got = []
        reader.subscribe(got.append)
        reader.read_while(lambda: len(got) >= 8)
        assert [e.line_number for e in got] == list(range(1, 9))


class TestReaderMalformed:
    def test_skips_malformed_and_keeps_going(self, caplog):
        reader = JournalReader(FIXTURES / "malformed", poll_interval=0.01)
        got = []
        reader.subscribe(got.append)
        with caplog.at_level("WARNING"):
            reader.read_while(lambda: len(got) >= 5)
        # only the valid events flow through; malformed lines dropped
        assert [e.event for e in got] == [
            "Fileheader", "StartJump", "FSDJump", "HullDamage", "Docked",
        ]
        warnings = [r.getMessage() for r in caplog.records
                    if r.levelname == "WARNING" and "malformed" in r.getMessage()]
        assert len(warnings) >= 3


class TestReaderRotation:
    def test_follows_rotation_to_new_session(self, tmp_path):
        f1 = tmp_path / "Journal.2026-01-01T000000.01.log"
        _write(f1, '{"event":"A"}\n{"event":"B"}\n')

        reader = JournalReader(tmp_path, poll_interval=0.01)
        got = []
        reader.subscribe(got.append)
        for _ in range(10):
            reader.step()
            if len(got) >= 2:
                break
        assert [e.event for e in got] == ["A", "B"]

        # a new session file appears -> the SAME reader follows it
        f2 = tmp_path / "Journal.2026-01-01T010000.02.log"
        _write(f2, '{"event":"C"}\n{"event":"D"}\n')
        for _ in range(10):
            reader.step()
            if len(got) >= 4:
                break
        # reader followed rotation to the new session file
        events = [e.event for e in got]
        assert events[-2:] == ["C", "D"]

    def test_line_counter_resets_on_rotation(self, tmp_path):
        f1 = tmp_path / "Journal.2026-01-01T000000.01.log"
        _write(f1, '{"event":"A"}\n{"event":"B"}\n')
        reader = JournalReader(tmp_path, poll_interval=0.01)
        got = []
        reader.subscribe(got.append)
        for _ in range(5):
            reader.step()
            if len(got) >= 2:
                break
        f2 = tmp_path / "Journal.2026-01-01T010000.02.log"
        _write(f2, '{"event":"C"}\n')
        for _ in range(5):
            reader.step()
            if len(got) >= 3:
                break
        # C is the first line of the new session file -> line_number 1
        assert got[-1].line_number == 1


class TestReaderRequiresDir:
    def test_requires_log_dir(self):
        with pytest.raises(ValueError):
            JournalReader(None)

    def test_requires_log_dir_empty_string(self):
        with pytest.raises(ValueError):
            JournalReader("")

    def test_subscribe_rejects_noncallable(self):
        reader = JournalReader(FIXTURES / "valid", poll_interval=0.01)
        with pytest.raises(TypeError):
            reader.subscribe(123)


class TestReaderRun:
    def test_run_emits_live_appends(self, tmp_path):
        import threading
        import time

        f = tmp_path / "Journal.2026-01-01T000000.01.log"
        _write(f, '{"event":"A"}\n')

        reader = JournalReader(tmp_path, poll_interval=0.01)
        stop = threading.Event()
        got = []
        reader.subscribe(lambda ev: got.append(ev.event))
        t = threading.Thread(target=reader.run, args=(stop,), daemon=True)
        t.start()

        # Append a new line while run() is blocking in the background.
        time.sleep(0.05)
        _write(f, '{"event":"A"}\n{"event":"B"}\n{"event":"C"}\n')
        deadline = time.monotonic() + 3.0
        while time.monotonic() < deadline and "C" not in got:
            time.sleep(0.02)
        stop.set()
        t.join(timeout=3.0)

        assert "A" in got
        assert "C" in got
        assert got.index("A") < got.index("B") < got.index("C")