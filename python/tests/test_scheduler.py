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
