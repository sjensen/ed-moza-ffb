from pathlib import Path

import pytest

from edjournal.tailer import JournalTailer


def _write(p: Path, text: str) -> None:
    with open(p, "w", encoding="utf-8", newline="") as fh:
        fh.write(text)


def _append(p: Path, text: str) -> None:
    with open(p, "a", encoding="utf-8", newline="") as fh:
        fh.write(text)


def _utime(p: Path, ts: float) -> None:
    import os
    os.utime(p, (ts, ts))


J1 = "Journal.2026-01-01T000000.01.log"
J2 = "Journal.2026-01-01T010000.02.log"


class TestNoJournal:
    def test_empty_dir_returns_nothing(self, tmp_path):
        t = JournalTailer(tmp_path)
        assert t.step() == []
        assert t.current_source is None

    def test_no_match_glob(self, tmp_path):
        _write(tmp_path / "Other.log", "x")
        t = JournalTailer(tmp_path)
        assert t.step() == []
        assert t.current_source is None

    def test_invalid_poll_interval(self, tmp_path):
        with pytest.raises(ValueError):
            JournalTailer(tmp_path, poll_interval=0)
        with pytest.raises(ValueError):
            JournalTailer(tmp_path, poll_interval=-1)


class TestTailExisting:
    def test_reads_existing_lines(self, tmp_path):
        _write(tmp_path / J1, '{"event":"A"}\n{"event":"B"}\n')
        t = JournalTailer(tmp_path, poll_interval=0.01)
        lines = t.step()
        assert [l.raw for l in lines] == ['{"event":"A"}', '{"event":"B"}']
        assert lines[0].is_first_line is True
        assert lines[0].rotated is False
        assert lines[1].is_first_line is False

    def test_empty_file(self, tmp_path):
        _write(tmp_path / J1, "")
        t = JournalTailer(tmp_path, poll_interval=0.01)
        assert t.step() == []

    def test_crlf_lines(self, tmp_path):
        _write(tmp_path / J1, '{"event":"A"}\r\n{"event":"B"}\r\n')
        t = JournalTailer(tmp_path, poll_interval=0.01)
        lines = t.step()
        assert [l.raw for l in lines] == ['{"event":"A"}', '{"event":"B"}']

    def test_trailing_incomplete_line_buffered(self, tmp_path):
        _write(tmp_path / J1, '{"event":"A"}\n{"event":"B')
        t = JournalTailer(tmp_path, poll_interval=0.01)
        lines = t.step()
        # incomplete trailing line must not be emitted yet
        assert [l.raw for l in lines] == ['{"event":"A"}']


class TestAppend:
    def test_follows_appends(self, tmp_path):
        path = tmp_path / J1
        _write(path, '{"event":"A"}\n')
        t = JournalTailer(tmp_path, poll_interval=0.01)
        assert [l.raw for l in t.step()] == ['{"event":"A"}']

        _append(path, '{"event":"B"}\n{"event":"C"}\n')
        # mtime granularity guard: multiple polls until caught up
        all_lines = []
        for _ in range(5):
            all_lines += t.step()
            if len(all_lines) >= 2:
                break
        assert [l.raw for l in all_lines] == ['{"event":"B"}', '{"event":"C"}']

    def test_no_duplicate_lines_across_polls(self, tmp_path):
        path = tmp_path / J1
        _write(path, '{"event":"A"}\n')
        t = JournalTailer(tmp_path, poll_interval=0.01)
        t.step()
        # no new data -> no lines
        assert t.step() == []
        # append more, only new line returned
        _append(path, '{"event":"B"}\n')
        lines = []
        for _ in range(5):
            lines += [l.raw for l in t.step()]
            if "B" in lines:
                break
        assert lines == ['{"event":"B"}']


class TestRotation:
    def test_follows_newer_file(self, tmp_path):
        f1 = tmp_path / J1
        _write(f1, '{"event":"A"}\n')
        t = JournalTailer(tmp_path, poll_interval=0.01)
        first = t.step()
        assert [l.raw for l in first] == ['{"event":"A"}']

        # rotation: a new, newer session file appears
        f2 = tmp_path / J2
        _write(f2, '{"event":"B"}\n{"event":"C"}\n')
        rotated = t.step()
        raws = [l.raw for l in rotated]
        assert raws == ['{"event":"B"}', '{"event":"C"}']
        assert rotated[0].is_first_line is True
        assert rotated[0].rotated is True
        assert rotated[1].rotated is False
        assert t.current_source == f2

    def test_rotation_order_independent_of_names(self, tmp_path):
        # Create a later-named file with the OLDER mtime, then an earlier-named
        # file with a strictly newer mtime.  The tailer must follow the file
        # with the newest mtime, regardless of name ordering.
        f2 = tmp_path / J2
        _write(f2, '{"event":"A"}\n')
        _utime(f2, 100.0)  # older
        t = JournalTailer(tmp_path, poll_interval=0.01)
        assert [l.raw for l in t.step()] == ['{"event":"A"}']

        f1 = tmp_path / J1
        _write(f1, '{"event":"B"}\n')
        _utime(f1, 200.0)  # strictly newer mtime
        lines = []
        for _ in range(5):
            lines += [l.raw for l in t.step()]
            if "B" in lines:
                break
        assert lines == ['{"event":"B"}']

    def test_truncation_recovers(self, tmp_path):
        path = tmp_path / J1
        _write(path, '{"event":"A"}\n')
        t = JournalTailer(tmp_path, poll_interval=0.01)
        t.step()

        # simulate an in-place truncation to a shorter file: the new size is
        # smaller than our read offset, which must trigger a restart.
        _write(path, '{"short":1}\n')
        lines = []
        for _ in range(20):
            lines += [l.raw for l in t.step()]
            if lines.count('{"short":1}') >= 1:
                break
        assert lines == ['{"short":1}']

    def test_same_size_rewrite_detected(self, tmp_path):
        # A rewrite that ends up the same byte-length as what we've read must
        # still be picked up.  This is caught via the mtime changing.
        path = tmp_path / J1
        _write(path, '{"event":"A"}\n{"event":"A"}\n')
        t = JournalTailer(tmp_path, poll_interval=0.01)
        assert [l.raw for l in t.step()] == ['{"event":"A"}', '{"event":"A"}']

        _write(path, '{"event":"Z"}\n{"event":"Z"}\n')  # same length
        _utime(path, 200.0)  # force a distinct newer mtime
        lines = []
        for _ in range(20):
            lines += [l.raw for l in t.step()]
            if lines.count('{"event":"Z"}') >= 2:
                break
        assert lines == ['{"event":"Z"}', '{"event":"Z"}']


class TestSourceTracking:
    def test_current_source_none_when_no_file(self, tmp_path):
        t = JournalTailer(tmp_path)
        assert t.current_source is None

    def test_close_clears_source(self, tmp_path):
        _write(tmp_path / J1, '{"event":"A"}\n')
        t = JournalTailer(tmp_path, poll_interval=0.01)
        t.step()
        assert t.current_source is not None
        t.close()
        assert t.current_source is None


def test_run_generator_with_stop(tmp_path):
    _write(tmp_path / J1, '{"event":"A"}\n')
    seen = []
    t = JournalTailer(tmp_path, poll_interval=0.01)
    for tail in t.run(stop_event=_StopAfter(1)):
        seen.append(tail.raw)
    assert seen == ['{"event":"A"}']


class _StopAfter:
    def __init__(self, n):
        self._n = n
        self._i = 0

    def is_set(self):
        self._i += 1
        return self._i > self._n