import pytest

from edjournal.bus import JournalBus
from edjournal.models import JournalEvent


def _ev(event="X"):
    return JournalEvent(event=event, entry={"event": event})


def test_subscribe_and_emit():
    bus = JournalBus()
    got = []
    bus.subscribe(got.append)
    bus.emit(_ev("A"))
    assert [e.event for e in got] == ["A"]


def test_order_preserved():
    bus = JournalBus()
    got = []
    bus.subscribe(got.append)
    for name in ("A", "B", "C"):
        bus.emit(_ev(name))
    assert [e.event for e in got] == ["A", "B", "C"]


def test_multiple_subscribers():
    bus = JournalBus()
    one, two = [], []
    bus.subscribe(one.append)
    bus.subscribe(two.append)
    bus.emit(_ev("A"))
    assert one and two


def test_subscriber_exception_does_not_kill_bus(caplog):
    bus = JournalBus()

    def bad(_):
        raise RuntimeError("boom")

    got = []
    bus.subscribe(bad)
    bus.subscribe(got.append)
    with caplog.at_level("ERROR"):
        bus.emit(_ev("A"))
    assert [e.event for e in got] == ["A"]  # other subscriber still got it


def test_unsubscribe():
    bus = JournalBus()
    got = []
    bus.subscribe(got.append)
    assert bus.unsubscribe(got.append) is True
    bus.emit(_ev("A"))
    assert got == []
    assert bus.unsubscribe(got.append) is False


def test_subscribe_rejects_non_callable():
    bus = JournalBus()
    with pytest.raises(TypeError):
        bus.subscribe(42)


def test_len_and_clear():
    bus = JournalBus()
    bus.subscribe(lambda e: None)
    bus.subscribe(lambda e: None)
    assert len(bus) == 2
    bus.clear()
    assert len(bus) == 0