"""Thread-per-scheduler and FakeClock-driven scheduler implementation."""

from __future__ import annotations

import math
import threading
import time
import weakref
from collections.abc import Callable
from dataclasses import dataclass
from datetime import timedelta
from typing import TYPE_CHECKING, Any, TypeVar

from . import ambient
from .clock import Clock, FakeClock, real_clock
from .errors import ReactiveException
from .reactive import safe_invoke
from .registry import register_scheduler, unregister_scheduler
from .timing import INF, Timing, TimingChange, normalize_delay

if TYPE_CHECKING:
    from .reaction import Reaction
    from .reactor import Reactor

T = TypeVar("T")


@dataclass(slots=True)
class _QueuedItem:
    due: float
    sequence: int
    heap_index: int = -1
    action: Callable[[], Any] | None = None
    reaction: Reaction | None = None
    reaction_weak: weakref.ref[Reaction] | None = None

    def get_reaction(self) -> Reaction | None:
        if self.reaction is not None:
            return self.reaction
        if self.reaction_weak is not None:
            return self.reaction_weak()
        return None


def _less(a: _QueuedItem, b: _QueuedItem) -> bool:
    if a.due != b.due:
        return a.due < b.due
    return a.sequence < b.sequence


class _SchedulerMeta(type):
    _default: Scheduler | None = None
    clock: Clock | None = None

    @property
    def current(cls) -> Scheduler | None:
        """The scheduler running on the current thread or asyncio task, or None."""
        return ambient.current_scheduler.get()

    @property
    def default(cls) -> Scheduler | None:
        """Fallback scheduler used when a reactor is created without one and no turn is active."""
        return cls._default

    @default.setter
    def default(cls, value: Scheduler | None) -> None:
        cls._default = value

    def set_clock(cls, clock: Clock | None) -> None:
        """Set the default clock for newly created schedulers and Scheduler.now()."""
        cls.clock = clock

    def now(cls) -> float:
        """Current monotonic time in seconds on the default clock."""
        clk = cls.clock if cls.clock is not None else real_clock
        return clk.now()


class Scheduler(metaclass=_SchedulerMeta):
    """Runs reactions and queued actions one at a time in due-time / FIFO order.

    With the default real_clock, each Scheduler owns a dedicated daemon worker thread
    (following C# ThreadScheduler semantics), supporting blocking run() across threads.

    When given a FakeClock (directly or via Scheduler.set_clock), the scheduler runs
    deterministically on that clock without spawning an OS thread.

    Due items are drained in batches bounded by max_batch_items (default 64) and
    max_batch_seconds (default 0.008 s), yielding between batches so self-retriggering
    reactions cannot starve other work.
    """

    def __init__(
        self,
        name: str | None = None,
        *,
        clock: Clock | None = None,
        max_batch_seconds: float = 0.008,
        max_batch_items: int = 64,
    ) -> None:
        if name is not None and (not isinstance(name, str) or name.strip() == ""):
            raise ReactiveException("name cannot be empty")
        if (
            isinstance(max_batch_seconds, bool)
            or not isinstance(max_batch_seconds, (int, float))
            or not math.isfinite(max_batch_seconds)
            or max_batch_seconds < 0.0
        ):
            raise ReactiveException("max_batch_seconds must be a non-negative finite number")
        if (
            isinstance(max_batch_items, bool)
            or not isinstance(max_batch_items, int)
            or max_batch_items < 1
        ):
            raise ReactiveException("max_batch_items must be a positive integer")

        self.name: str | None = name
        self._clock: Clock = clock if clock is not None else (Scheduler.clock or real_clock)
        self._max_batch_seconds: float = float(max_batch_seconds)
        self._max_batch_items: int = max_batch_items

        self._lock = threading.RLock()
        self._cond = threading.Condition(self._lock)
        self._micro_gen: int = 0
        self._finishing: bool = False
        self._finished: bool = False
        self._finished_event = threading.Event()

        self._heap: list[_QueuedItem] = []
        self._next_sequence: int = 0
        self._reactors: set[Reactor] = set()
        self._weak_reactors: set[weakref.ref[Reactor]] = set()
        self._outers: set[Reaction] = set()

        # FakeClock / event-loop scheduling state
        self._posted: str | None = None  # None | "micro" | "timer"
        self._timer_id: int | None = None
        self._timer_due: float | None = None

        self._uses_thread: bool = self._should_use_thread()
        self._thread: threading.Thread | None = None

        register_scheduler(self)

        if self._uses_thread:
            self._thread = threading.Thread(
                target=self._thread_loop,
                name=f"fluorine-{self.name or 'scheduler'}",
                daemon=True,
            )
            self._thread.start()

    def _should_use_thread(self) -> bool:
        return not isinstance(self._clock, FakeClock)

    def __repr__(self) -> str:
        return f"Scheduler({self.name!r})" if self.name else "Scheduler()"

    def __str__(self) -> str:
        return self.name or "Scheduler"

    def now(self) -> float:
        """Current time in seconds on this scheduler's clock."""
        return self._clock.now()

    @property
    def is_finishing(self) -> bool:
        """True once shutdown() has been requested."""
        return self._finishing

    @property
    def is_finished(self) -> bool:
        """True once shutdown has finished disposing all reactors."""
        return self._finished

    def wait_finished(self, timeout: float | None = None) -> bool:
        """Block until this scheduler has finished shutting down."""
        return self._finished_event.wait(timeout=timeout)

    def _try_add_reactor(self, reactor: Reactor) -> bool:
        with self._lock:
            if self._finishing:
                return False
            if reactor.keep_alive:
                self._reactors.add(reactor)
            else:
                def _cleanup(ref: weakref.ref[Reactor]) -> None:
                    with self._lock:
                        self._weak_reactors.discard(ref)

                self._weak_reactors.add(weakref.ref(reactor, _cleanup))
            return True

    def _remove_reactor(self, reactor: Reactor) -> None:
        with self._lock:
            self._reactors.discard(reactor)
            if not reactor.keep_alive:
                to_drop = [ref for ref in self._weak_reactors if ref() is reactor or ref() is None]
                for ref in to_drop:
                    self._weak_reactors.discard(ref)

    def queue(
        self,
        action: Callable[[], Any] | None,
        delay: float | int | timedelta = 0.0,
    ) -> None:
        """Place action on this scheduler's queue, optionally after delay seconds."""
        if action is None:
            return
        if not callable(action):
            raise TypeError("queue expects a callable")
        delay_sec = normalize_delay(delay)
        with self._lock:
            if self._finishing:
                return
            due = self.now() + delay_sec
            seq = self._next_sequence
            self._next_sequence += 1
            item = _QueuedItem(due=due, sequence=seq, action=action)
            self._heap_push(item)
            self._notify_work()

    def run(self, action: Callable[[], T] | None) -> T | None:
        """Run action on this scheduler and return its result.

        - If called on this scheduler's own thread/turn, runs inline.
        - On a threaded scheduler, blocks the calling thread until action completes
          and re-raises any exception raised by action.
        - On a FakeClock scheduler, runs inline when no other scheduler is active,
          or raises ReactiveException if another scheduler is currently active.
        """
        if action is None:
            return None
        if not callable(action):
            raise TypeError("run expects a callable")
        if self._finishing:
            raise ReactiveException("Scheduler is shutting down")

        current = ambient.current_scheduler.get()
        if current is self:
            return action()

        if self._uses_thread:
            done = threading.Event()
            box_result: list[Any] = []
            box_error: list[BaseException] = []

            def _wrapper() -> None:
                try:
                    box_result.append(action())
                except BaseException as exc:  # noqa: BLE001
                    box_error.append(exc)
                finally:
                    done.set()

            with self._lock:
                if self._finishing:
                    raise ReactiveException("Scheduler is shutting down")
                seq = self._next_sequence
                self._next_sequence += 1
                item = _QueuedItem(due=self.now(), sequence=seq, action=_wrapper)
                self._heap_push(item)
                self._notify_work()

            done.wait()
            if box_error:
                raise box_error[0]
            if not box_result:
                raise ReactiveException("Scheduler shut down before action ran")
            return box_result[0]

        # FakeClock / non-threaded mode
        if current is not None and current is not self:
            raise ReactiveException(
                "Cannot synchronously run on a scheduler while another scheduler is current"
            )
        tok = ambient.current_scheduler.set(self)
        try:
            return action()
        finally:
            ambient.current_scheduler.reset(tok)

    def execute(self, reaction: Reaction) -> None:
        """Run reaction inline on this scheduler (only when not currently recording)."""
        if self._finishing:
            return
        current = ambient.current_scheduler.get()
        if current is not None and current is not self:
            raise ReactiveException("execute can only be performed on the reaction's scheduler")
        if ambient.recording_reaction.get() is not None:
            raise ReactiveException("Cannot execute a reaction while another one is recording")

        tok_sched = ambient.current_scheduler.set(self)
        before_reaction = ambient.current_reaction.get()
        added_outer = False
        if before_reaction is not None and before_reaction not in self._outers:
            self._outers.add(before_reaction)
            added_outer = True
        try:
            already = reaction in self._outers
            if not already:
                self._requeue(reaction, TimingChange.unschedule())
            reaction._nested_run(already)
        finally:
            if added_outer and before_reaction is not None:
                self._outers.discard(before_reaction)
            ambient.current_scheduler.reset(tok_sched)

    def shutdown(self) -> None:
        """Request shutdown of this scheduler and disposal of its reactors."""
        with self._lock:
            if self._finishing:
                return
            self._finishing = True
            self._notify_work()

    def _requeue(self, reaction: Reaction, change: TimingChange) -> None:
        with self._lock:
            if self._finishing and change.start_at < INF:
                return
            new_timing = reaction._timing.apply(change)
            reaction._timing = new_timing
            existing = reaction._heap_item

            if not new_timing.queued:
                if existing is not None:
                    self._heap_remove(existing)
                    reaction._heap_item = None
                return

            new_due = new_timing.effective_start
            if existing is not None:
                if existing.due == new_due:
                    return
                old_due = existing.due
                existing.due = new_due
                if new_due < old_due:
                    self._sift_up(existing.heap_index)
                else:
                    self._sift_down(existing.heap_index)
            else:
                seq = self._next_sequence
                self._next_sequence += 1
                if reaction._keep_alive:
                    item = _QueuedItem(due=new_due, sequence=seq, reaction=reaction)
                else:
                    item = _QueuedItem(due=new_due, sequence=seq, reaction_weak=weakref.ref(reaction))
                reaction._heap_item = item
                self._heap_push(item)
            self._notify_work()

    def _unschedule(self, reaction: Reaction) -> None:
        with self._lock:
            reaction._timing = Timing.unscheduled()
            existing = reaction._heap_item
            if existing is not None:
                self._heap_remove(existing)
                reaction._heap_item = None

    # ---- Indexed min-heap (caller holds self._lock) ----

    def _heap_push(self, item: _QueuedItem) -> None:
        idx = len(self._heap)
        item.heap_index = idx
        self._heap.append(item)
        self._sift_up(idx)

    def _heap_pop(self) -> _QueuedItem:
        top = self._heap[0]
        last = self._heap.pop()
        top.heap_index = -1
        if self._heap:
            last.heap_index = 0
            self._heap[0] = last
            self._sift_down(0)
        return top

    def _heap_remove(self, item: _QueuedItem) -> None:
        idx = item.heap_index
        if idx < 0 or idx >= len(self._heap):
            return
        last = self._heap.pop()
        item.heap_index = -1
        if idx < len(self._heap):
            last.heap_index = idx
            self._heap[idx] = last
            self._sift_up(idx)
            self._sift_down(last.heap_index)

    def _sift_up(self, idx: int) -> None:
        heap = self._heap
        while idx > 0:
            parent = (idx - 1) >> 1
            if _less(heap[idx], heap[parent]):
                heap[idx], heap[parent] = heap[parent], heap[idx]
                heap[idx].heap_index = idx
                heap[parent].heap_index = parent
                idx = parent
            else:
                break

    def _sift_down(self, idx: int) -> None:
        heap = self._heap
        n = len(heap)
        while True:
            left = (idx << 1) + 1
            right = left + 1
            smallest = idx
            if left < n and _less(heap[left], heap[smallest]):
                smallest = left
            if right < n and _less(heap[right], heap[smallest]):
                smallest = right
            if smallest != idx:
                heap[idx], heap[smallest] = heap[smallest], heap[idx]
                heap[idx].heap_index = idx
                heap[smallest].heap_index = smallest
                idx = smallest
            else:
                break

    # ---- Dispatch & execution ----

    def _notify_work(self) -> None:
        """Caller holds self._lock."""
        if self._uses_thread:
            self._cond.notify()
        else:
            self._schedule_clock_turn()

    def _post_microtask(self) -> None:
        """Post a clock turn as a microtask. A later yield can invalidate it."""
        assert isinstance(self._clock, FakeClock)
        gen = self._micro_gen
        def turn() -> None:
            if gen != self._micro_gen:
                return
            self._clock_turn()
        self._clock.queue_microtask(turn)

    def _schedule_clock_turn(self, force_timer: bool = False) -> None:
        """Schedule a turn on FakeClock (caller holds self._lock)."""
        assert isinstance(self._clock, FakeClock)
        if self._finished:
            return
        if self._finishing:
            if self._posted != "micro":
                self._cancel_clock_timer()
                self._posted = "micro"
                self._post_microtask()
            return
        if not self._heap:
            self._cancel_clock_timer()
            return

        next_due = self._heap[0].due
        now = self._clock.now()
        if next_due <= now and not force_timer:
            if self._posted != "micro":
                self._cancel_clock_timer()
                self._posted = "micro"
                self._post_microtask()
        else:
            if self._posted == "micro":
                if not force_timer:
                    return
                # Yielding: drop the pending microtask so the next turn waits for a timer.
                self._micro_gen += 1
                self._posted = None
            delay = max(0.0, next_due - now)
            target_due = now + delay
            if self._posted == "timer" and self._timer_due is not None and self._timer_due <= target_due:
                return
            self._cancel_clock_timer()
            self._posted = "timer"
            self._timer_due = target_due
            self._timer_id = self._clock.set_timeout(self._clock_turn, delay)

    def _cancel_clock_timer(self) -> None:
        if self._timer_id is not None and isinstance(self._clock, FakeClock):
            self._clock.clear_timeout(self._timer_id)
        self._timer_id = None
        self._timer_due = None
        if self._posted == "timer":
            self._posted = None

    def _clock_turn(self) -> None:
        with self._lock:
            self._posted = None
            self._timer_id = None
            self._timer_due = None
        self._run_batch(yield_with_timer=True)

    def _run_batch(self, *, yield_with_timer: bool) -> bool:
        """Drain up to max_batch_items / max_batch_seconds of due work.

        Returns True if the scheduler finished shutting down.
        """
        tok_sched = ambient.current_scheduler.set(self)
        start_time = self.now()
        count = 0
        yielded = False
        try:
            while True:
                with self._lock:
                    if self._finishing:
                        break
                    if not self._heap:
                        break
                    now = self.now()
                    if self._heap[0].due > now:
                        break
                    if count >= self._max_batch_items or (
                        count > 0 and (now - start_time) >= self._max_batch_seconds
                    ):
                        yielded = True
                        break
                    item = self._heap_pop()
                    reaction = item.get_reaction()
                    if reaction is not None:
                        reaction._heap_item = None
                        reaction._timing = Timing.unscheduled()

                count += 1
                if item.action is not None:
                    safe_invoke(item.action)
                elif reaction is not None:
                    reaction._run()

            if self._finishing and not self._finished:
                self._complete_shutdown()
                return True

            if not self._uses_thread and isinstance(self._clock, FakeClock):
                with self._lock:
                    self._schedule_clock_turn(force_timer=yielded and yield_with_timer)
            return False
        finally:
            ambient.current_scheduler.reset(tok_sched)

    def _thread_loop(self) -> None:
        while True:
            with self._lock:
                while not self._finishing:
                    if not self._heap:
                        self._cond.wait()
                        continue
                    wait = self._heap[0].due - self.now()
                    if wait <= 0.0:
                        break
                    self._cond.wait(timeout=wait)
                if self._finishing:
                    break
            done = self._run_batch(yield_with_timer=False)
            if done:
                return
            # Yield briefly between batches so other threads are not starved
            time.sleep(0)

        tok_sched = ambient.current_scheduler.set(self)
        try:
            self._complete_shutdown()
        finally:
            ambient.current_scheduler.reset(tok_sched)

    def _complete_shutdown(self) -> None:
        with self._lock:
            if self._finished:
                return
            strong = list(self._reactors)
            self._reactors.clear()
            weak_live = [r for ref in self._weak_reactors if (r := ref()) is not None]
            self._weak_reactors.clear()
            for item in self._heap:
                item.heap_index = -1
                r = item.get_reaction()
                if r is not None:
                    r._heap_item = None
                    r._timing = Timing.unscheduled()
            self._heap.clear()
            self._cancel_clock_timer()

        for reactor in strong:
            reactor._dispose_from_shutdown()
        for reactor in weak_live:
            reactor._dispose_from_shutdown()

        with self._lock:
            self._finished = True
            self._finished_event.set()
        unregister_scheduler(self)
