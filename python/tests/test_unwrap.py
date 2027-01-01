from __future__ import annotations
import pytest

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


def test_unwrap_subscribes_on_read_not_on_write_and_leaves_plain_fields():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))

    class Box:
        def __init__(self):
            self.x = Register(1)
            self.label = "a"
            self.count = 0

    obj = unwrap(Box())
    seen: list[int] = []
    label_runs = 0
    write_runs = 0
    reactor.add(lambda: seen.append(obj.x))

    def labels():
        nonlocal label_runs
        label_runs += 1
        _ = obj.label
        _ = obj.count

    def writer():
        nonlocal write_runs
        write_runs += 1
        obj.x = 99

    reactor.add(labels)
    reactor.add(writer)
    clock.drain()
    assert seen == [1, 99]
    assert label_runs == 1 and write_runs == 1
    obj.label = "b"
    obj.count = 1
    clock.drain()
    assert label_runs == 1 and write_runs == 1


def test_unwrap_stores_register_assigned_later_and_keeps_list():
    from fluorine.reactive_list import ReactiveList

    class Box:
        pass

    obj = unwrap(Box())
    x = Register(3)
    obj.x = x
    assert obj.x == 3
    assert x.value == 3

    class Holder:
        def __init__(self):
            self.items = ReactiveList(["a"])

    holder = unwrap(Holder())
    assert isinstance(holder.items, ReactiveList)
    holder.items.append("b")
    assert holder.items.count == 2


def test_unwrap_rejects_none_and_primitives():
    for bad in (None, 1, "text", True):
        with pytest.raises(TypeError):
            unwrap(bad)


def test_reactive_object_methods_subscribe_and_bare_instance():
    class Point(ReactiveObject):
        def __init__(self, x, y):
            self.x = Register(x)
            self.y = Register(y)
            self.moves = 0

        def move_by(self, dx):
            self.x = self.x + dx
            self.moves += 1
            return self.x

        def total(self):
            return self.x + self.y

    p = Point(1, 2)
    assert isinstance(p, Point) and isinstance(p, ReactiveObject)
    assert p.move_by(4) == 5
    assert p.moves == 1
    assert isinstance(ReactiveObject(), ReactiveObject)

    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    q = Point(1, 2)
    seen: list[int] = []
    move_reads = 0
    reactor.add(lambda: seen.append(q.total()))

    def moves():
        nonlocal move_reads
        move_reads += 1
        _ = q.moves

    reactor.add(moves)
    clock.drain()
    assert seen == [3]
    q.move_by(1)
    clock.drain()
    assert seen == [3, 4]
    assert move_reads == 1
    q.y = 2
    clock.drain()
    assert seen == [3, 4]
    q.y = 7
    clock.drain()
    assert seen == [3, 4, 9]
