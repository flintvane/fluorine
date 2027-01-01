from __future__ import annotations

from fluorine import FakeClock, Reactive, Reactor, Register, Reaction, Scheduler


def test_when_queued_fires_once_and_runs_paused():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    flag = Register(False)
    other = Register(1)
    fired: list[tuple[bool, int]] = []

    reactor.when(
        lambda: flag.value,
        lambda: fired.append((Reaction.is_recording, other.value)),
    )
    # Never inline
    assert fired == []
    clock.drain()
    assert fired == []

    flag.value = True
    clock.drain()
    assert fired == [(False, 1)]

    # Later changes do not re-fire
    flag.value = False
    clock.drain()
    flag.value = True
    other.value = 2
    clock.drain()
    assert fired == [(False, 1)]


def test_when_cancelled_by_clear_or_dispose():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    flag = Register(False)
    fired = 0

    def bump():
        nonlocal fired
        fired += 1

    reactor.when(lambda: flag.value, bump)
    clock.drain()
    reactor.clear()
    flag.value = True
    clock.drain()
    assert fired == 0


def test_when_exception_in_condition_keeps_waiting():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    errors: list[BaseException] = []
    Reactive.unhandled_exception = errors.append

    step = Register(0)
    fired = 0

    def cond():
        v = step.value
        if v == 1:
            raise ValueError("cond-err")
        return v == 2

    def on_done():
        nonlocal fired
        fired += 1

    reactor.when(cond, on_done)
    clock.drain()
    step.value = 1
    clock.drain()
    assert len(errors) == 1
    assert fired == 0

    step.value = 2
    clock.drain()
    assert fired == 1


def test_when_already_true_runs_once_not_inline_and_drops_reaction():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    ready = Register(True)
    checks = 0
    fired = 0

    def pred():
        nonlocal checks
        checks += 1
        return ready.value

    def action():
        nonlocal fired
        fired += 1

    reactor.when(pred, action)
    assert checks == 0 and fired == 0
    clock.drain()
    assert checks == 1 and fired == 1
    assert len(reactor._reactions) == 0
    ready.value = False
    ready.value = True
    clock.drain()
    assert checks == 1 and fired == 1


def test_when_predicate_over_several_registers():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    x, y, enabled = Register(0), Register(0), Register(False)
    checks = 0
    fired = 0

    def pred():
        nonlocal checks
        checks += 1
        total = x.value + y.value
        return enabled.value and total > 10

    def action():
        nonlocal fired
        fired += 1

    reactor.when(pred, action)
    clock.drain()
    assert checks == 1
    x.value = 6
    clock.drain()
    y.value = 6
    clock.drain()
    assert fired == 0 and checks == 3
    enabled.value = True
    clock.drain()
    assert fired == 1 and checks == 4


def test_when_drops_register_predicate_stopped_reading():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    use_a, a, b = Register(True), Register(0), Register(0)
    checks = 0
    fired = 0

    def pred():
        nonlocal checks
        checks += 1
        return a.value > 5 if use_a.value else b.value > 5

    def action():
        nonlocal fired
        fired += 1

    reactor.when(pred, action)
    clock.drain()
    use_a.value = False
    clock.drain()
    assert checks == 2
    a.value = 9
    clock.drain()
    assert checks == 2 and fired == 0
    b.value = 9
    clock.drain()
    assert fired == 1


def test_when_action_writing_predicate_register_does_not_rerun():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    count = Register(0)
    fired = 0

    def action():
        nonlocal fired
        fired += 1
        count.value = count.value + 1

    reactor.when(lambda: count.value >= 1, action)
    clock.drain()
    count.value = 1
    clock.drain()
    clock.drain()
    assert fired == 1
    assert count.value == 2


def test_when_truthy_predicate_and_null_action():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    name = Register("")
    fired = 0

    def action():
        nonlocal fired
        fired += 1

    reactor.when(lambda: name.value, action)
    clock.drain()
    assert fired == 0
    name.value = "Ada"
    clock.drain()
    assert fired == 1

    ready = Register(False)
    checks = 0

    def pred():
        nonlocal checks
        checks += 1
        return ready.value

    reactor.when(pred, None)
    clock.drain()
    ready.value = True
    clock.drain()
    assert checks == 2
    ready.value = False
    clock.drain()
    assert checks == 2


def test_when_on_disposed_reactor_creates_nothing_and_dispose_before_first_check_cancels():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    reactor.dispose()
    checks = 0

    def pred():
        nonlocal checks
        checks += 1
        return True

    reactor.when(pred, lambda: None)
    clock.drain()
    assert checks == 0

    early = Reactor(Scheduler(clock=clock))
    soon = Register(True)
    fired = 0

    def bump():
        nonlocal fired
        fired += 1

    early.when(lambda: soon.value, bump)
    early.dispose()
    clock.drain()
    assert fired == 0


def test_when_action_exception_is_reported_after_discard():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    errors: list[BaseException] = []
    Reactive.unhandled_exception = errors.append
    ready = Register(False)
    calls = 0

    def action():
        nonlocal calls
        calls += 1
        raise RuntimeError("action failed")

    reactor.when(lambda: ready.value, action)
    clock.drain()
    ready.value = True
    clock.drain()
    assert calls == 1
    assert len(errors) == 1
    assert len(reactor._reactions) == 0
    ready.value = False
    ready.value = True
    clock.drain()
    assert calls == 1


def test_when_runs_on_reactors_scheduler():
    clock = FakeClock()
    worker = Scheduler(clock=clock)
    other = Scheduler(clock=clock)
    Scheduler.default = other
    reactor = Reactor(worker)
    ready = Register(False)
    ran_on: list[object] = []
    reactor.when(lambda: ready.value, lambda: ran_on.append(Scheduler.current))
    clock.drain()
    ready.value = True
    clock.drain()
    assert ran_on == [worker]

    fallback = Scheduler(clock=clock)
    ambient = Scheduler(clock=clock)
    Scheduler.default = fallback
    ready2 = Register(False)
    seen: dict[str, object] = {}

    def make():
        created = Reactor()
        seen["sched"] = created.scheduler
        created.when(lambda: ready2.value, lambda: seen.__setitem__("ran", Scheduler.current))

    ambient.queue(make)
    clock.drain()
    ready2.value = True
    clock.drain()
    assert seen["sched"] is ambient
    assert seen["ran"] is ambient
