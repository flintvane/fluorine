"""Spec-keyed tests aligned with spec/semantics.md."""

from __future__ import annotations

import threading
import pytest

from fluorine import (
    ChangeKind,
    FakeClock,
    Reactive,
    ReactiveException,
    ReactiveHashedSet,
    ReactiveList,
    ReactiveObject,
    ReactiveSortedSet,
    Reactor,
    Register,
    Reaction,
    Scheduler,
)


def test_s3_self_requeue_runs_on_next_turn():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    reg = Register(0)
    log: list[int] = []

    def rx():
        v = reg.value
        log.append(v)
        if v < 3:
            reg.value = v + 1

    reactor.add(rx)
    clock.drain()
    assert log == [0, 1, 2, 3]


def test_s4_equal_write_does_not_trigger():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    reg = Register(7)
    runs = 0

    def rx():
        nonlocal runs
        _ = reg.value
        runs += 1

    reactor.add(rx)
    clock.drain()
    assert runs == 1
    reg.value = 7
    clock.drain()
    assert runs == 1


def test_s6_multiple_writes_coalesce_single_queued_run():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    reg = Register(0)
    seen: list[int] = []

    reactor.add(lambda: seen.append(reg.value))
    clock.drain()
    assert seen == [0]

    reg.value = 1
    reg.value = 2
    reg.value = 3
    clock.drain()
    assert seen == [0, 3]


def test_s8_dependencies_kept_up_to_exception():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    errors: list[BaseException] = []
    Reactive.unhandled_exception = errors.append

    x = Register(1)
    y = Register(10)
    seen: list[tuple[int, int]] = []

    def rx():
        xv = x.value
        if xv == 1:
            raise RuntimeError("fail-on-1")
        seen.append((xv, y.value))

    reactor.add(rx)
    clock.drain()
    assert len(errors) == 1
    assert seen == []

    # y was not read before the exception, so writing y does not re-run
    y.value = 20
    clock.drain()
    assert len(errors) == 1

    # x was read before the exception, so writing x re-runs and succeeds
    x.value = 2
    clock.drain()
    assert seen == [(2, 20)]


def test_s11_reactor_clear_keeps_reactor_usable():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    reg = Register(1)
    seen: list[int] = []

    reactor.add(lambda: seen.append(reg.value))
    clock.drain()
    assert seen == [1]

    reactor.clear()
    reg.value = 2
    clock.drain()
    assert seen == [1]

    # Reactor is still usable after clear()
    reactor.add(lambda: seen.append(reg.value * 10))
    clock.drain()
    assert seen == [1, 20]


def test_s12_shutdown_disposes_reactors_and_rejects_new_ones():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    reg = Register(1)
    runs = 0

    reactor.add(lambda: (reg.value, None))
    clock.drain()

    sched.shutdown()
    clock.drain()
    assert sched.is_finished is True
    assert reactor.is_disposed is True

    r2 = Reactor(sched)
    assert r2.is_disposed is True
    assert r2.add(lambda: None) is None

    reg.value = 2
    clock.drain()
    assert runs == 0


def test_s12_shutdown_from_inside_threaded_turn_does_not_deadlock():
    sched = Scheduler("self-stop")
    done = threading.Event()

    def stop_self():
        Reactive.shutdown()
        done.set()

    sched.queue(stop_self)
    assert done.wait(timeout=2.0)
    assert sched.wait_finished(timeout=2.0)
    assert sched.is_finished is True


def test_reactive_object_preserves_collections_and_computed_dedupes():
    class Model(ReactiveObject):
        def __init__(self) -> None:
            self.n = Register(1)
            self.items = ReactiveList([10, 20])

    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    m = Model()
    assert isinstance(m.items, ReactiveList)

    parity: Register[int] = Register(-1)
    parity_runs = 0
    reactor.computed(parity, lambda: m.n % 2)

    def watch_parity():
        nonlocal parity_runs
        _ = parity.value
        parity_runs += 1

    reactor.add(watch_parity)
    clock.drain()
    assert parity.value == 1
    assert parity_runs == 1  # FIFO: computed ran first, then watch_parity saw 1

    m.n = 3  # same parity: downstream does not re-run
    clock.drain()
    assert parity_runs == 1

    m.n = 4  # parity changes to 0
    clock.drain()
    assert parity.value == 0
    assert parity_runs == 2


def test_collection_clear_and_list_mutations():
    lst = ReactiveList([1, 2, 3])
    lst.insert(1, 99)
    assert list(lst.value) == [1, 99, 2, 3]
    assert lst.remove_at(1) == 99
    assert lst.pop() == 3
    assert lst.remove(2) is True
    assert lst.remove(999) is False
    lst.clear()
    assert len(lst) == 0

    ss = ReactiveSortedSet([3, 1, 2])
    ss.clear()
    assert len(ss) == 0

    hs = ReactiveHashedSet(["a", "b"])
    hs.clear()
    assert len(hs) == 0


def test_computed_unchanged_when_function_throws_and_dispose_stops_updates():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    errors: list[BaseException] = []
    Reactive.unhandled_exception = errors.append
    source = Register(1)
    dest = Register(5)
    fail = True

    def compute():
        value = source.value
        if fail:
            raise RuntimeError("compute")
        return value * 2

    reaction = reactor.computed(dest, compute)
    clock.drain()
    assert dest.value == 5
    assert len(errors) == 1
    fail = False
    source.value = 3
    clock.drain()
    assert dest.value == 6
    reaction.dispose()
    source.value = 10
    clock.drain()
    assert dest.value == 6


def test_read_inside_equals_is_attributed_to_running_reaction():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    other = Register(0)

    def eq(nxt, prev):
        _ = other.value
        return nxt == prev

    reg = Register(0, equals=eq)
    runs = 0

    def rx():
        nonlocal runs
        runs += 1
        if runs == 1:
            reg.value = 1

    reactor.add(rx)
    clock.drain()
    assert runs == 1
    other.value = 1
    clock.drain()
    assert runs == 2


def test_reaction_created_by_another_reaction_is_queued():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    created = 0

    def outer():
        nonlocal created
        if created > 0:
            return
        created += 1

        def inner():
            nonlocal created
            created += 1

        reactor.add(inner)

    reactor.add(outer)
    clock.drain()
    assert created == 2


def test_manual_trigger_queues_readers_without_subscribing():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    reg = Register(1, name="shadow")
    seen: list[int] = []
    runs = 0

    def reader():
        reg.record_read()
        seen.append(reg.value)

    def silent():
        nonlocal runs
        runs += 1

    reactor.add(reader)
    reactor.add(silent)
    clock.drain()
    reg.trigger_reactions()
    clock.drain()
    assert seen == [1, 1]
    assert runs == 1
    assert reg.name == "shadow"
