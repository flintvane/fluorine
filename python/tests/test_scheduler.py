from __future__ import annotations

import asyncio
import threading
import pytest

from fluorine import (
    AsyncioScheduler,
    FakeClock,
    Reactive,
    ReactiveException,
    Reactor,
    Register,
    Scheduler,
)


def test_fifo_and_due_order():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    order: list[str] = []
    sched.queue(lambda: order.append("later"), delay=0.5)
    sched.queue(lambda: order.append("first"))
    sched.queue(lambda: order.append("second"))
    sched.queue(lambda: order.append("earlier"), delay=0.2)
    clock.drain()
    assert order == ["first", "second"]
    clock.advance(0.2)
    assert order == ["first", "second", "earlier"]
    clock.advance(0.3)
    assert order == ["first", "second", "earlier", "later"]


def test_batch_item_cap_yields_with_timer():
    clock = FakeClock()
    sched = Scheduler(clock=clock, max_batch_items=4)
    ran = 0
    for _ in range(10):
        def _step():
            nonlocal ran
            ran += 1
        sched.queue(_step)
    clock.flush()
    assert ran == 4
    clock.drain()
    assert ran == 10


def test_threaded_scheduler_blocking_run_and_exception():
    sched = Scheduler("worker")
    worker_tid = sched.run(threading.get_ident)
    assert worker_tid != threading.get_ident()
    assert sched.run(lambda: Scheduler.current is sched) is True

    # Nested run on same scheduler runs inline without deadlock
    assert sched.run(lambda: sched.run(lambda: 42)) == 42

    # Exception propagates to caller
    with pytest.raises(RuntimeError, match="caller-sees-this"):
        sched.run(lambda: (_ for _ in ()).throw(RuntimeError("caller-sees-this")))

    sched.shutdown()
    assert sched.wait_finished(timeout=2.0) is True
    assert sched.is_finished is True


def test_threaded_scheduler_cross_thread_reactions():
    sched = Scheduler("bg")
    reactor = Reactor(sched)
    reg = Register(0)
    done = threading.Event()
    seen: list[int] = []

    def observe():
        v = reg.value
        seen.append(v)
        if v == 5:
            done.set()

    reactor.add(observe)
    assert sched.run(lambda: None) is None
    for i in range(1, 6):
        reg.value = i
        sched.run(lambda: None)

    assert done.wait(timeout=2.0)
    assert seen[-1] == 5
    Reactive.shutdown()
    assert sched.is_finished is True


def test_scheduler_default_and_missing_scheduler():
    with pytest.raises(ReactiveException):
        Reactor()

    clock = FakeClock()
    sched = Scheduler(clock=clock)
    Scheduler.default = sched
    r = Reactor()
    assert r.scheduler is sched


def test_fake_clock_run_from_other_scheduler_raises():
    clock = FakeClock()
    s1 = Scheduler("s1", clock=clock)
    s2 = Scheduler("s2", clock=clock)
    errors: list[BaseException] = []
    Reactive.unhandled_exception = errors.append

    s1.queue(lambda: s2.run(lambda: 1))
    clock.drain()
    assert len(errors) == 1
    assert isinstance(errors[0], ReactiveException)


def test_asyncio_scheduler_basic_and_delayed():
    async def main():
        sched = AsyncioScheduler(name="aio")
        reactor = Reactor(sched)
        reg = Register(1)
        seen: list[int] = []
        done = asyncio.Event()

        def rx():
            seen.append(reg.value)
            if reg.value == 2:
                done.set()

        reactor.add(rx)
        await asyncio.sleep(0.01)
        assert seen == [1]

        reg.value = 2
        await asyncio.wait_for(done.wait(), timeout=2.0)
        assert seen == [1, 2]

        res = await sched.run_async(lambda: Scheduler.current is sched)
        assert res is True

        # Delayed action
        flag = asyncio.Event()
        sched.queue(flag.set, delay=0.02)
        await asyncio.wait_for(flag.wait(), timeout=2.0)

        sched.shutdown()
        await sched.wait_finished_async()
        assert sched.is_finished is True

    asyncio.run(main())


def test_reactor_uses_current_scheduler_before_default():
    clock = FakeClock()
    fallback = Scheduler(clock=clock)
    other = Scheduler(clock=clock)
    Scheduler.default = fallback
    seen: dict[str, object] = {}

    def probe():
        seen["implicit"] = Reactor().scheduler
        seen["null"] = Reactor(None).scheduler

    Reactor(other).add(probe)
    clock.drain()
    assert seen["implicit"] is other
    assert Scheduler.current is None
    assert Reactor(other).scheduler is other


def test_scheduler_rejects_empty_name_and_run_executes_inline():
    clock = FakeClock()
    with pytest.raises(ReactiveException):
        Scheduler("   ", clock=clock)
    scheduler = Scheduler(clock=clock)
    assert scheduler.run(lambda: 4) == 4
    assert scheduler.run(None) is None
    seen: dict[str, object] = {}

    def queued():
        seen["current"] = Scheduler.current
        seen["nested"] = scheduler.run(lambda: Scheduler.current)

    scheduler.queue(queued)
    clock.drain()
    assert seen["current"] is scheduler
    assert seen["nested"] is scheduler
    assert Scheduler.current is None


def test_shutdown_drops_queued_work_and_second_shutdown_does_nothing():
    clock = FakeClock()
    scheduler = Scheduler(clock=clock)
    reactor = Reactor(scheduler)
    reg = Register(0)
    runs = 0
    action = 0

    def rx():
        nonlocal runs
        runs += 1
        _ = reg.value

    reactor.add(rx)
    clock.drain()

    def act():
        nonlocal action
        action += 1

    scheduler.queue(act)
    reg.value = 1
    scheduler.shutdown()
    scheduler.shutdown()
    clock.drain()
    assert runs == 1
    assert action == 0
    assert reactor.add(lambda: None) is None
    reg.value = 2
    clock.drain()
    assert runs == 1
    assert scheduler.is_finished is True


def test_shutdown_lets_running_reaction_finish_as_last_work():
    clock = FakeClock()
    scheduler = Scheduler(clock=clock)
    reactor = Reactor(scheduler)
    reg = Register(0)
    runs = 0
    finishing = False

    def rx():
        nonlocal runs, finishing
        runs += 1
        _ = reg.value
        if runs == 1:
            reg.value = 1
            scheduler.shutdown()
            finishing = scheduler.is_finishing

            def later():
                nonlocal runs
                runs += 10

            scheduler.queue(later)

    from fluorine import Reaction

    reactor.add(rx)
    clock.drain()
    assert finishing is True
    assert runs == 1
    assert scheduler.is_finished is True
    assert Reaction.current is None


def test_reactive_shutdown_stops_every_scheduler_without_waiting_for_current():
    clock = FakeClock()
    first = Scheduler(clock=clock)
    second = Scheduler(clock=clock)
    Reactor(first).add(lambda: Reactive.shutdown())
    clock.drain()
    assert first.is_finished is True
    assert second.is_finished is True


def test_missing_or_throwing_exception_handler_warns(caplog):
    import logging

    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    Reactive.unhandled_exception = None
    with caplog.at_level(logging.WARNING, logger="fluorine"):
        reactor.add(lambda: (_ for _ in ()).throw(RuntimeError("bare")))
        clock.drain()
        assert sum("Fluorine warning" in rec.getMessage() for rec in caplog.records) == 1
        caplog.clear()

        def bad_handler(error):
            raise RuntimeError("handler")

        Reactive.unhandled_exception = bad_handler
        reactor.add(lambda: (_ for _ in ()).throw(RuntimeError("again")))
        clock.drain()
        assert sum("Fluorine warning" in rec.getMessage() for rec in caplog.records) == 2


def test_fake_clock_moves_only_on_advance():
    clock = FakeClock(10)
    fired = 0

    def fire():
        nonlocal fired
        fired += 1

    clock.set_timeout(fire, 5)
    clock.flush()
    assert fired == 0
    clock.advance(4)
    assert fired == 0
    clock.advance(1)
    assert fired == 1
    assert clock.time == 15
    with pytest.raises(Exception):
        clock.advance(-1)


def test_batch_stops_when_shutdown_called_inside_item():
    clock = FakeClock()
    scheduler = Scheduler(clock=clock)
    ran: list[int] = []

    def first():
        ran.append(1)
        scheduler.shutdown()

    scheduler.queue(first)
    scheduler.queue(lambda: ran.append(2))
    scheduler.queue(lambda: ran.append(3))
    clock.drain()
    assert ran == [1]
    assert scheduler.is_finished is True


def test_self_retriggering_reaction_yields_so_shutdown_can_finish():
    clock = FakeClock()
    scheduler = Scheduler(clock=clock, max_batch_items=16)
    reactor = Reactor(scheduler)
    reg = Register(0)
    runs = 0

    def rx():
        nonlocal runs
        runs += 1
        reg.value
        reg.value = reg.value + 1

    reactor.add(rx)
    clock.flush()
    assert runs == 16
    scheduler.shutdown()
    clock.drain()
    assert runs == 16
    assert scheduler.is_finished is True


def test_batch_time_budget_yields_then_resumes():
    clock = FakeClock()
    scheduler = Scheduler(clock=clock, max_batch_seconds=0.008, max_batch_items=1000)
    ran = 0

    def step():
        nonlocal ran
        ran += 1
        clock._time += 0.005

    for _ in range(5):
        scheduler.queue(step)
    clock.flush()
    assert ran == 2
    clock.drain()
    assert ran == 4
    clock.drain()
    assert ran == 5


def test_negative_batch_budget_rejected():
    clock = FakeClock()
    with pytest.raises(ReactiveException):
        Scheduler(clock=clock, max_batch_seconds=-1)
    with pytest.raises(ReactiveException):
        Scheduler(clock=clock, max_batch_items=0)


def test_threaded_run_blocks_until_action_completes_and_returns_result():
    sched = Scheduler("blocking")
    started = threading.Event()
    release = threading.Event()
    finished = threading.Event()
    result: list[object] = []

    def slow():
        started.set()
        release.wait(timeout=2.0)
        return "done"

    def caller():
        result.append(sched.run(slow))
        finished.set()

    t = threading.Thread(target=caller)
    t.start()
    assert started.wait(timeout=2.0)
    assert not finished.wait(timeout=0.1)
    release.set()
    assert finished.wait(timeout=2.0)
    t.join(timeout=2.0)
    assert result == ["done"]
    sched.shutdown()
    assert sched.wait_finished(timeout=2.0)


def test_due_reactions_and_twenty_actions_run_in_one_turn():
    clock = FakeClock()
    scheduler = Scheduler(clock=clock)
    reactor = Reactor(scheduler)
    order: list[str] = []
    reactor.add(lambda: order.append("a"))
    reactor.add(lambda: order.append("b"))
    assert order == []
    clock.flush()
    assert order == ["a", "b"]
    ran = 0

    def hit():
        nonlocal ran
        ran += 1

    for _ in range(20):
        scheduler.queue(hit)
    clock.flush()
    assert ran == 20


def test_run_refuses_while_another_scheduler_is_current():
    clock = FakeClock()
    first = Scheduler("first", clock=clock)
    second = Scheduler("second", clock=clock)
    caught: list[BaseException] = []

    def probe():
        try:
            second.run(lambda: None)
        except ReactiveException as e:
            caught.append(e)

    Reactor(first).add(probe)
    clock.drain()
    assert len(caught) == 1


def _async_reads_scenario(sched, settle):
    """A task started inside a reaction must not subscribe that reaction (spec 10.2)."""
    reactor = Reactor(sched)
    a = Register(0)
    b = Register(0)
    c = Register(0)
    runs: list[int] = []
    task_reads: list[tuple[int, int]] = []

    async def work():
        before = c.value          # read before the first await, still not the run
        await asyncio.sleep(0.01)
        task_reads.append((before, b.value))   # read after the await

    def rx():
        runs.append(a.value)
        asyncio.create_task(work())

    reactor.add(rx)
    return reactor, a, b, c, runs, task_reads


def test_asyncio_task_started_in_reaction_does_not_record_on_asyncio_scheduler():
    async def main():
        sched = AsyncioScheduler()

        async def settle():
            for _ in range(5):
                await asyncio.sleep(0.01)

        reactor, a, b, c, runs, task_reads = _async_reads_scenario(sched, settle)
        await settle()
        assert runs == [0]
        assert len(task_reads) == 1

        b.value = 1
        await settle()
        c.value = 1
        await settle()
        assert runs == [0], "reads made by the async task subscribed the reaction"

        a.value = 1
        await settle()
        assert runs == [0, 1], "the reaction's own synchronous read must still subscribe"

        sched.shutdown()
        await sched.wait_finished_async()

    asyncio.run(main())


def test_asyncio_task_started_in_reaction_does_not_record_on_fake_clock():
    async def main():
        clock = FakeClock()
        sched = Scheduler(clock=clock)
        reactor, a, b, c, runs, task_reads = _async_reads_scenario(sched, None)
        clock.drain()
        for _ in range(5):
            await asyncio.sleep(0.01)
        assert runs == [0]
        assert len(task_reads) == 1

        b.value = 1
        c.value = 1
        clock.drain()
        for _ in range(5):
            await asyncio.sleep(0.01)
        assert runs == [0], "reads made by the async task subscribed the reaction"

        a.value = 1
        clock.drain()
        assert runs == [0, 1]
        sched.shutdown()

    asyncio.run(main())


def test_thread_started_in_reaction_with_copied_context_does_not_record():
    import contextvars

    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    a = Register(0)
    b = Register(0)
    runs: list[int] = []

    def rx():
        runs.append(a.value)
        ctx = contextvars.copy_context()
        t = threading.Thread(target=ctx.run, args=(lambda: b.value,))
        t.start()
        t.join()

    reactor.add(rx)
    clock.drain()
    assert runs == [0]
    b.value = 1
    clock.drain()
    assert runs == [0]
    a.value = 1
    clock.drain()
    assert runs == [0, 1]
