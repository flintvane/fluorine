from __future__ import annotations

from fluorine import (
    FakeClock,
    ReactiveField,
    ReactiveObject,
    Reactor,
    Register,
    Scheduler,
    reactive,
    reactive_field,
    unwrap,
)


def test_reactive_field_descriptor():
    class Point:
        x: ReactiveField[int] = reactive_field(0)
        y: ReactiveField[int] = reactive_field(0)

    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    p = Point()
    sums: list[int] = []

    reactor.add(lambda: sums.append(p.x + p.y))
    clock.drain()
    assert sums == [0]

    p.x = 3
    clock.drain()
    assert sums == [0, 3]

    p.y = 4
    clock.drain()
    assert sums == [0, 3, 7]


def test_reactive_object_and_reactive_decorator():
    class Counter(ReactiveObject):
        def __init__(self) -> None:
            self.count = Register(1)
            self.doubled = 0

        @reactive
        def sync(self) -> None:
            self.doubled = self.count * 2

    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    c = Counter()
    wired = reactor.add_reactive_methods(c)
    assert len(wired) == 1
    assert wired[0].name == "sync"
    clock.drain()
    assert c.doubled == 2

    c.count = 5
    clock.drain()
    assert c.doubled == 10


def test_unwrap_leaves_register_subclasses_intact():
    class CustomReg(Register[int]):
        pass

    class Box:
        def __init__(self) -> None:
            self.plain = Register(10)
            self.sub = CustomReg(20)

    b = unwrap(Box())
    assert b.plain == 10
    assert isinstance(b.sub, CustomReg)
    b.plain = 15
    assert b.plain == 15
