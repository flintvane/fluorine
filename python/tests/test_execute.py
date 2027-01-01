from __future__ import annotations

import pytest

from fluorine import FakeClock, ReactiveException, Reactor, Register, Reaction, Scheduler


def test_execute_inline_and_cycle_guard():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    reg = Register(1)
    seen: list[int] = []

    r = reactor.add(lambda: seen.append(reg.value))
    assert r is not None
    # Execute inline before clock drains
    r.execute()
    assert seen == [1]
    # Queued run was unscheduled by execute
    clock.drain()
    assert seen == [1]

    # Executing while recording raises ReactiveException
    outer_err: list[BaseException] = []

    def outer():
        try:
            r.execute()
        except ReactiveException as e:
            outer_err.append(e)

    reactor.add(outer)
    clock.drain()
    assert len(outer_err) == 1

    # Executing a reaction inside itself, while it is paused, merges into the outer run
    runs = 0
    stage = 0
    a, b, c = Register(0), Register(0), Register(0)
    r_self: list[Reaction | None] = [None]

    def self_rx():
        nonlocal runs
        runs += 1
        if stage == 0:
            _ = c.value
        elif stage == 1:
            _ = a.value
            Reaction.pause(_nested)
        elif stage == 2:
            _ = b.value
        else:
            _ = a.value
            _ = b.value

    def _nested():
        nonlocal stage
        stage = 2
        assert r_self[0] is not None
        r_self[0].execute()
        stage = 1

    r_self[0] = reactor.add(self_rx)
    clock.drain()
    assert runs == 1
    stage = 1
    r_self[0].execute()
    assert runs == 3
    stage = 3
    c.value = 1
    clock.drain()
    assert runs == 3  # c was dropped by the merged run
    b.value = 1
    clock.drain()
    assert runs == 4
    a.value = 1
    clock.drain()
    assert runs == 5


def _errors():
    from fluorine import Reactive

    errors: list[BaseException] = []
    Reactive.unhandled_exception = errors.append
    return errors


def test_execute_inside_paused_reaction_restores_outer_pause():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    inner_runs = 0

    def inner_fn():
        nonlocal inner_runs
        inner_runs += 1

    inner = reactor.add(inner_fn)
    seen: dict[str, object] = {}
    done = False

    def outer_fn():
        nonlocal done
        if done:
            return
        done = True
        seen["before"] = inner_runs

        def paused():
            inner.execute()
            seen["after"] = inner_runs
            seen["current"] = Reaction.current
            seen["recording"] = Reaction.is_recording

        Reaction.pause(paused)

    outer = reactor.add(outer_fn)
    clock.drain()
    assert seen["before"] == 1
    assert seen["after"] == 2
    assert seen["current"] is outer
    assert seen["recording"] is False
    clock.drain()
    assert inner_runs == 2


def test_execute_refuses_while_another_scheduler_is_current():
    clock = FakeClock()
    home = Reactor(Scheduler(clock=clock))
    other = Reactor(Scheduler(clock=clock))
    runs = 0

    def fn():
        nonlocal runs
        runs += 1

    reaction = home.add(fn)
    clock.drain()
    caught: list[BaseException] = []

    def probe():
        try:
            reaction.execute()
        except ReactiveException as e:
            caught.append(e)

    other.add(probe)
    clock.drain()
    assert len(caught) == 1
    assert runs == 1


def test_execute_does_nothing_once_shutdown_has_begun():
    clock = FakeClock()
    scheduler = Scheduler(clock=clock)
    reactor = Reactor(scheduler)
    runs = 0

    def fn():
        nonlocal runs
        runs += 1

    reaction = reactor.add(fn)
    clock.drain()
    seen: dict[str, object] = {}

    def shutdown_then_execute():
        scheduler.shutdown()
        seen["finishing"] = scheduler.is_finishing
        reaction.execute()
        seen["after"] = runs

    scheduler.queue(shutdown_then_execute)
    clock.drain()
    assert seen["finishing"] is True
    assert seen["after"] == 1


def test_execute_records_reads_logs_exceptions_and_starts_unpaused():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    errors = _errors()
    reg = Register(0)
    runs = 0
    armed = False
    recording = False

    def fn():
        nonlocal runs, recording
        runs += 1
        if not armed:
            return
        recording = Reaction.is_recording
        _ = reg.value
        raise RuntimeError("inline")

    reaction = reactor.add(fn)
    clock.drain()
    errors.clear()
    armed = True
    reaction.execute()
    assert runs == 2
    assert recording is True
    assert len(errors) == 1
    assert Reaction.current is None
    reg.value = 1
    clock.drain()
    assert runs == 3


def test_execute_restores_outer_reaction_after_inner_exception():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    errors = _errors()
    armed = False

    def inner_fn():
        if armed:
            raise RuntimeError("inner")

    inner = reactor.add(inner_fn)
    clock.drain()
    errors.clear()
    seen: dict[str, object] = {}
    done = False

    def outer_fn():
        nonlocal done, armed
        if done:
            return
        done = True
        armed = True

        def paused():
            inner.execute()
            seen["current"] = Reaction.current
            seen["recording"] = Reaction.is_recording

        Reaction.pause(paused)

    outer = reactor.add(outer_fn)
    clock.drain()
    assert seen["current"] is outer
    assert seen["recording"] is False
    assert len(errors) == 1


def test_execute_keeps_a_different_inline_reactions_reads_separate():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    x, y = Register(0), Register(0)
    inner_runs = 0
    read_y = False

    def inner_fn():
        nonlocal inner_runs
        inner_runs += 1
        if read_y:
            _ = y.value

    inner = reactor.add(inner_fn)
    outer_runs = 0
    nest = False

    def outer_fn():
        nonlocal outer_runs, nest, read_y
        outer_runs += 1
        _ = x.value
        if nest:
            nest = False

            def paused():
                nonlocal read_y
                read_y = True
                inner.execute()

            Reaction.pause(paused)

    reactor.add(outer_fn)
    clock.drain()
    assert (outer_runs, inner_runs) == (1, 1)
    nest = True
    x.value = 1
    clock.drain()
    assert (outer_runs, inner_runs) == (2, 2)
    y.value = 1
    clock.drain()
    assert (outer_runs, inner_runs) == (2, 3)


def test_execute_nested_calls_run_lambda_each_time_and_queue_one_run_after():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    runs = 0
    depth = 0
    reaction = None

    def fn():
        nonlocal runs, depth
        runs += 1
        if depth > 0:
            depth -= 1
            Reaction.pause(lambda: reaction.execute())
            depth += 1

    reaction = reactor.add(fn)
    clock.drain()
    depth = 2
    reaction.execute()
    assert runs == 4

    runs = 0
    stage = 0
    nested_once = False
    again = None

    def again_fn():
        nonlocal runs, stage, nested_once
        runs += 1
        if stage == 1 and not nested_once:
            nested_once = True

            def paused():
                nonlocal stage
                stage = 2
                again.execute()
                stage = 1

            Reaction.pause(paused)
            stage = 0
        elif stage == 2:
            again.trigger()

    again = reactor.add(again_fn)
    clock.drain()
    assert runs == 1
    stage = 1
    again.execute()
    assert runs == 3
    clock.drain()
    assert runs == 4
    clock.drain()
    assert runs == 4


def test_execute_replaces_waiting_run_then_later_trigger_queues_one():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    runs = 0

    def fn():
        nonlocal runs
        runs += 1

    reaction = reactor.add(fn)
    clock.drain()
    reaction.trigger()
    reaction.execute()
    assert runs == 2
    clock.drain()
    assert runs == 2
    reaction.execute()
    reaction.trigger()
    reaction.trigger()
    assert runs == 3
    clock.drain()
    assert runs == 4


def test_execute_runs_nothing_when_reaction_is_disposed():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    runs = 0

    def fn():
        nonlocal runs
        runs += 1

    reaction = reactor.add(fn)
    clock.drain()
    reaction.dispose()
    clock.drain()
    reaction.execute()
    clock.drain()
    assert runs == 1
