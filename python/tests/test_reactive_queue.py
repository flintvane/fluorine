from __future__ import annotations
import pytest

from fluorine import FakeClock, Reactive, Reaction, Reactor, Scheduler
from fluorine.reactive_queue import ReactiveQueue


def test_queue_double_ended_and_head_tail_signals():
    clock = FakeClock()
    sched = Scheduler(clock=clock)
    reactor = Reactor(sched)
    q = ReactiveQueue([10, 20])

    heads: list[int | None] = []
    tails: list[int | None] = []

    def watch_head():
        try:
            heads.append(q.peek_front())
        except IndexError:
            heads.append(None)

    def watch_tail():
        try:
            tails.append(q.peek_back())
        except IndexError:
            tails.append(None)

    reactor.add(watch_head)
    reactor.add(watch_tail)
    clock.drain()
    assert (heads, tails) == ([10], [20])

    q.push_back(30)
    clock.drain()
    assert heads == [10]
    assert tails == [20, 30]

    q.push_front(5)
    clock.drain()
    assert heads == [10, 5]
    assert tails == [20, 30]

    assert q.pop_front() == 5
    assert q.pop_back() == 30
    clock.drain()
    assert heads[-1] == 10
    assert tails[-1] == 20


def test_queue_fifo_both_ends_and_empty_pop():
    q = ReactiveQueue([1, 2])
    q.push_back(3)
    q.push_front(0)
    assert q.pop_front() == 0
    assert q.pop_back() == 3
    assert q.try_pop_front() == (True, 1)
    assert q.try_pop_back() == (True, 2)
    assert q.try_pop_front() == (False, None)
    with pytest.raises(IndexError):
        q.pop_front()
    q.push_back(None)
    assert q.try_pop_front() == (True, None)


def test_queue_consumer_takes_one_item_per_run_and_follows_up_when_empty():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    q = ReactiveQueue([1, 2])
    taken = []

    def consumer():
        ok, item = q.try_pop_front()
        taken.append(item if ok else "empty")

    reactor.add(consumer)
    clock.drain()
    assert taken == [1, 2, "empty"]


def test_queue_empty_pop_subscribes_and_next_push_delivers():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    errors = []
    Reactive.unhandled_exception = errors.append
    q = ReactiveQueue()
    seen = []

    def consumer():
        seen.append(q.pop_front())

    reactor.add(consumer)
    clock.drain()
    assert len(errors) == 1
    q.push_back(7)
    clock.drain()
    assert seen == [7]


def test_queue_count_reruns_on_every_size_change():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    q = ReactiveQueue()
    counts = []
    reactor.add(lambda: counts.append(q.count))
    clock.drain()
    q.push_back(1)
    clock.drain()
    q.push_front(2)
    clock.drain()
    q.clear()
    clock.drain()
    q.clear()
    clock.drain()
    assert counts == [0, 1, 2, 0]


def test_queue_paused_pop_consumes_without_subscribing():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    q = ReactiveQueue([1])
    runs = 0

    def rx():
        nonlocal runs
        runs += 1
        Reaction.pause(lambda: q.try_pop_front())

    reactor.add(rx)
    clock.drain()
    assert q.count == 0
    q.push_back(2)
    clock.drain()
    assert runs == 1


def test_queue_tail_consumer_takes_one_per_run_and_draining_follows_up_once():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    one = ReactiveQueue([1, 2, 3])
    drained = ReactiveQueue([1, 2, 3])
    one_runs = 0
    drain_runs = 0
    one_seen, drain_seen = [], []

    def one_consumer():
        nonlocal one_runs
        one_runs += 1
        ok, item = one.try_pop_back()
        if ok:
            one_seen.append(item)

    def drain_consumer():
        nonlocal drain_runs
        drain_runs += 1
        while True:
            ok, item = drained.try_pop_back()
            if not ok:
                break
            drain_seen.append(item)

    reactor.add(one_consumer)
    reactor.add(drain_consumer)
    clock.drain()
    assert one_seen == [3, 2, 1] and one_runs == 4
    assert drain_seen == [3, 2, 1] and drain_runs == 2


def test_queue_push_then_pop_in_same_run_still_schedules_follow_up():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    q = ReactiveQueue()
    runs = 0

    def rx():
        nonlocal runs
        runs += 1
        if runs == 1:
            q.push_back(1)
            q.try_pop_front()

    reactor.add(rx)
    clock.drain()
    assert runs == 2


def test_queue_shared_items_are_taken_once_across_reactions():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    q = ReactiveQueue([1, 2, 3])
    taken = []

    def consumer():
        ok, item = q.try_pop_front()
        if ok:
            taken.append(item)

    reactor.add(consumer)
    reactor.add(consumer)
    clock.drain()
    assert sorted(taken) == [1, 2, 3]


def test_queue_head_watch_dropped_when_later_run_does_not_pop():
    clock = FakeClock()
    reactor = Reactor(Scheduler(clock=clock))
    q = ReactiveQueue([1])
    runs = 0
    pop = True

    def rx():
        nonlocal runs
        runs += 1
        if pop:
            q.try_pop_front()
        else:
            _ = q.count

    reaction = reactor.add(rx)
    clock.drain()
    pop = False
    reaction.trigger()
    clock.drain()
    before = runs
    q.push_front(5)
    clock.drain()
    # count subscribes to size changes only, so pushing changes count and reruns once
    assert runs == before + 1


def test_queue_construction_copies_source_and_rejects_none():
    src = [1, 2]
    q = ReactiveQueue(src)
    src.append(3)
    assert q.count == 2
    assert ReactiveQueue().count == 0
    with pytest.raises(TypeError):
        ReactiveQueue(None)


def test_queue_picture_is_snapshot_and_value_assignment_points_to_push():
    q = ReactiveQueue([1, 2])
    picture = q.value
    q.push_back(3)
    assert tuple(picture) == (1, 2)
    with pytest.raises(TypeError, match="push_front or push_back"):
        q.set_value(None)


def test_queue_clear_empties_and_leaves_empty_queue_alone():
    q = ReactiveQueue([1, 2, 2])
    q.clear()
    assert q.count == 0
    q.clear()
    assert q.count == 0
