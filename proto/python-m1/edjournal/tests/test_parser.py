import json

import pytest

from edjournal.parser import (
    JournalParseError,
    dict_to_event,
    parse_line,
    parse_line_iter,
)


class TestParseLine:
    def test_valid_line(self):
        ev = parse_line('{"timestamp":"2026-01-01T00:00:00Z",'
                         '"event":"FSDJump","StarSystem":"Sol"}')
        assert ev.event == "FSDJump"
        assert ev.timestamp == "2026-01-01T00:00:00Z"
        assert ev.entry["StarSystem"] == "Sol"

    def test_trailing_newline_stripped(self):
        ev = parse_line('{"event":"Docked"}\n')
        assert ev.event == "Docked"

    def test_crlf_trailing(self):
        ev = parse_line('{"event":"Docked"}\r\n')
        assert ev.event == "Docked"

    @pytest.mark.parametrize("bad", [
        "",
        "   ",
        "\n",
        "\t",
    ])
    def test_empty(self, bad):
        with pytest.raises(JournalParseError):
            parse_line(bad)

    @pytest.mark.parametrize("bad", [
        "not json",
        "{'single': 'quotes'}",
        '{"unclosed": ',
        'no-json-here',
        "### totally malformed",
    ])
    def test_invalid_json(self, bad):
        with pytest.raises(JournalParseError):
            parse_line(bad)

    def test_non_object_json(self):
        for raw in ("[1,2,3]", '"string"', "42", "null"):
            with pytest.raises(JournalParseError):
                parse_line(raw)

    def test_missing_event_field(self):
        with pytest.raises(JournalParseError):
            parse_line('{"timestamp":"2026-01-01T00:00:00Z","foo":1}')

    def test_empty_event_field(self):
        with pytest.raises(JournalParseError):
            parse_line('{"event":""}')

    def test_non_string_event(self):
        with pytest.raises(JournalParseError):
            parse_line('{"event":123}')

    def test_unicode_content(self):
        ev = parse_line('{"event":"Music","MusicTrack":"бэ—-日本語"}')
        assert ev.event == "Music"
        assert ev.entry["MusicTrack"] == "бэ—-日本語"


class TestParseLineIter:
    def test_skips_malformed_lines(self):
        text = ('{"event":"A"}\n'
                'malformed\n'
                '{"event":"B"}\n'
                '\n'
                '{"event":"C"}')
        events = list(parse_line_iter(text, source="/x/y.log"))
        assert [e.event for e in events] == ["A", "B", "C"]

    def test_line_numbers(self):
        text = ('{"event":"A"}\n'
                'malformed\n'
                '{"event":"B"}')
        events = list(parse_line_iter(text))
        assert events[0].line_number == 1
        assert events[1].line_number == 3
        assert events[0].source is None

    def test_start_line_offset(self):
        events = list(parse_line_iter('{"event":"A"}', start_line=10))
        assert events[0].line_number == 10


class TestDictToEvent:
    def test_wraps(self):
        ev = dict_to_event({"event": "X", "timestamp": "t"}, source="s")
        assert ev.event == "X"
        assert ev.timestamp == "t"
        assert ev.source == "s"


def test_event_is_serializable():
    ev = parse_line(json.dumps({"event": "FSDJump", "StarSystem": "Sol"}))
    ev.entry["StarSystem"] == "Sol"  # sanity
    d = json.loads(json.dumps(ev.entry))
    assert d["event"] == "FSDJump"