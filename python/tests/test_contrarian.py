"""Contrarian checks of specified behaviour that the ported JS tests do not cover.

Each test names the rule it checks: semantics.md section numbers, or the Python manual page.
"""

from __future__ import annotations

import gc
import threading
import weakref

from fluorine import FakeClock, Reaction, Reactor, Register, Scheduler


def test_s16_11_execute_overrides_suspension_and_future_start():
    """16.11: inline execution runs a suspended or future-triggered reaction at once and clears that timing."""
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    runs: list[float] = []
    reaction = reactor.add(lambda: runs.append(clock.time))
    clock.drain()
    assert runs == [0.0]

    reaction.suspend(5.0)
    reaction.trigger(3.0)
    reaction.execute()
    assert runs == [0.0, 0.0]

    clock.advance(10.0)
    assert runs == [0.0, 0.0], "the waiting run, its future start or its suspension survived the inline run"

    reaction.trigger()
    clock.drain()
    assert runs == [0.0, 0.0, 10.0], "a suspension left over from before the inline run held the next trigger"


def test_s16_11_suspension_set_by_inline_run_holds_the_next_run():
    """16.11 with 16.9: a suspension that the inline run itself sets stays in place for the next run."""
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    reg = Register(0)
    runs: list[float] = []

    def rx():
        runs.append(clock.time)
        _ = reg.value
        if len(runs) == 2:
            Reaction.run_not_before(4.0)

    reaction = reactor.add(rx)
    clock.drain()
    reaction.execute()
    assert runs == [0.0, 0.0]

    reg.value = 1
    clock.drain()
    assert runs == [0.0, 0.0]
    clock.advance(4.0)
    assert runs == [0.0, 0.0, 4.0]


def test_s16_9_nested_self_run_keeps_timing_set_by_outer_run():
    """16.9: a nested run in which the reaction re-enters itself does not reset its start time or suspension."""
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    times: list[float] = []
    holder: list[Reaction] = []

    def rx():
        times.append(clock.time)
        if len(times) == 1:
            Reaction.run_after(2.0)
            Reaction.run_not_before(1.0)
            Reaction.pause(lambda: holder[0].execute())

    holder.append(reactor.add(rx))
    clock.drain()
    assert times == [0.0, 0.0], "the nested self run executes the lambda once more"

    clock.advance(1.9)
    assert times == [0.0, 0.0]
    clock.advance(0.1)
    assert times == [0.0, 0.0, 2.0]


def test_s16_9_timing_set_by_nested_self_run_applies_to_next_run():
    """16.9 and 10.10: a future start set inside a nested self run belongs to the outermost run's next run."""
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    times: list[float] = []
    holder: list[Reaction] = []

    def rx():
        times.append(clock.time)
        if len(times) == 1:
            Reaction.pause(lambda: holder[0].execute())
        elif len(times) == 2:
            Reaction.run_after(2.0)

    holder.append(reactor.add(rx))
    clock.drain()
    assert times == [0.0, 0.0]
    clock.advance(1.9)
    assert times == [0.0, 0.0]
    clock.advance(0.1)
    assert times == [0.0, 0.0, 2.0]


def test_s16_9_trigger_during_nested_self_run_waits_for_outer_suspension():
    """10.11 and 16.9: a trigger during a nested self run queues a run after the outermost run, held by its suspension."""
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    reg = Register(0)
    times: list[float] = []
    holder: list[Reaction] = []

    def rx():
        times.append(clock.time)
        _ = reg.value
        if len(times) == 1:
            Reaction.run_not_before(3.0)

            def nested():
                holder[0].execute()
                reg.value = 5  # trigger during the nested run

            Reaction.pause(nested)

    holder.append(reactor.add(rx))
    clock.drain()
    assert times == [0.0, 0.0]
    clock.advance(2.9)
    assert times == [0.0, 0.0]
    clock.advance(0.1)
    assert times == [0.0, 0.0, 3.0]


def test_s16_5_suspension_after_an_ended_one_starts_from_now():
    """16.5: a suspension that has ended is forgotten; a later suspension starts from the moment it is requested."""
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    runs: list[float] = []
    reaction = reactor.add(lambda: runs.append(clock.time))
    clock.drain()

    reaction.suspend(1.0)
    clock.advance(2.0)
    reaction.suspend(1.0)  # ends at t=3.0, not at 1.0 + 1.0 counted from the old one
    reaction.trigger()
    clock.advance(0.9)
    assert runs == [0.0]
    clock.advance(0.1)
    assert runs == [0.0, 3.0]


def test_s16_6_future_trigger_during_suspension_waits_for_suspension_end():
    """16.6: a future trigger queued while suspended runs when the suspension ends if that is later."""
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    runs: list[float] = []
    reaction = reactor.add(lambda: runs.append(clock.time))
    clock.drain()

    reaction.suspend(3.0)
    reaction.trigger(1.0)
    clock.advance(2.0)
    assert runs == [0.0]
    clock.advance(1.0)
    assert runs == [0.0, 3.0]


def test_s16_10_future_trigger_does_not_run_after_dispose_or_shutdown():
    """16.10: once disposed, or once its scheduler is shutting down, a future trigger causes no run."""
    clock = FakeClock()
    scheduler = Scheduler(clock=clock)
    reactor = Reactor(scheduler)
    runs: list[str] = []

    disposed = reactor.add(lambda: runs.append("disposed"))
    clock.drain()
    disposed.trigger(1.0)
    disposed.dispose()

    pending = reactor.add(lambda: runs.append("pending"))
    clock.drain()
    pending.trigger(1.0)
    scheduler.shutdown()
    clock.advance(2.0)
    assert runs == ["disposed", "pending"]
    assert scheduler.is_finished is True


def test_s12_13_timed_queued_run_does_not_keep_weak_reactor_alive():
    """12.13: a timed queued run of a weak reactor's reaction does not keep the reactor alive."""
    clock = FakeClock()
    scheduler = Scheduler(clock=clock)
    runs: list[float] = []

    def make_weak() -> weakref.ref[Reactor]:
        reactor = Reactor(scheduler, keep_alive=False)
        reaction = reactor.add(lambda: runs.append(clock.time))
        clock.drain()
        reaction.trigger(1.0)
        return weakref.ref(reactor)

    ref = make_weak()
    gc.collect()
    assert ref() is None
    clock.advance(2.0)
    assert runs == [0.0]


def test_s12_4_work_queued_through_disposed_reactor_is_dropped():
    """12.4: work queued through a disposed reactor is dropped silently."""
    clock = FakeClock()
    scheduler = Scheduler(clock=clock)
    reactor = Reactor(scheduler)
    hits: list[str] = []

    reactor.dispose()
    reactor.queue(lambda: hits.append("immediate"))
    reactor.queue(lambda: hits.append("delayed"), 1.0)
    clock.advance(2.0)
    assert hits == []


def test_s13_8_write_from_another_thread_does_not_wait_for_running_reaction():
    """13.8 and 4.1: a writer never waits for a reaction to run, and the reaction ends up seeing the last write."""
    scheduler = Scheduler("contrarian-writer")
    reactor = Reactor(scheduler)
    reg = Register(0)
    in_run = threading.Event()
    release = threading.Event()
    seen: list[int] = []

    def rx():
        value = reg.value
        seen.append(value)
        if len(seen) == 1:
            in_run.set()
            release.wait(10)

    reactor.add(rx)
    assert in_run.wait(10)

    wrote = threading.Event()

    def writer():
        reg.value = 1
        reg.value = 2
        wrote.set()

    threading.Thread(target=writer).start()
    assert wrote.wait(10), "a write waited for the running reaction"
    release.set()
    scheduler.run(lambda: None)
    assert seen[-1] == 2
    scheduler.shutdown()
    scheduler.wait_finished(10)
