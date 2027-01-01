"""Injectable clocks for real-time and deterministic tests.

All durations and timestamps are monotonic float seconds.
"""

from __future__ import annotations

import math
import time
from collections.abc import Callable
from dataclasses import dataclass
from datetime import timedelta
from typing import Protocol, runtime_checkable


def _to_seconds(value: float | int | timedelta) -> float:
    if isinstance(value, timedelta):
        sec = value.total_seconds()
    elif isinstance(value, bool) or not isinstance(value, (int, float)):
        raise TypeError("delay must be a float, int, or timedelta")
    else:
        sec = float(value)
    if not math.isfinite(sec) or sec < 0.0:
        raise ValueError("seconds must be a non-negative finite number")
    return sec


@runtime_checkable
class Clock(Protocol):
    """Minimal clock interface used by Scheduler."""

    def now(self) -> float:
        """Current monotonic time in seconds."""
        ...


class RealClock:
    """Real monotonic clock backed by time.monotonic()."""

    def now(self) -> float:
        return time.monotonic()


real_clock = RealClock()


@dataclass
class _TimerEntry:
    id: int
    due: float
    fn: Callable[[], None]
    cancelled: bool = False


class FakeClock:
    """A deterministic clock whose time moves only when tests advance it.

    flush() runs queued microtasks without firing timers.
    drain() runs microtasks and every timer whose due time is at or before now().
    advance(seconds) moves time forward and runs everything that comes due in order.
    """

    def __init__(self, start: float = 0.0) -> None:
        if isinstance(start, bool) or not isinstance(start, (int, float)) or not math.isfinite(start):
            raise ValueError("start must be a finite number")
        self._time: float = float(start)
        self._micro: list[Callable[[], None]] = []
        self._timers: list[_TimerEntry] = []
        self._next_id: int = 1

    def now(self) -> float:
        """Current fake time in seconds."""
        return self._time

    @property
    def time(self) -> float:
        """Current fake time in seconds."""
        return self._time

    def queue_microtask(self, fn: Callable[[], None]) -> None:
        """Queue a callback to run on the next flush() or drain()."""
        self._micro.append(fn)

    def set_timeout(self, fn: Callable[[], None], delay: float | int | timedelta) -> int:
        """Schedule fn to run after delay seconds."""
        sec = max(0.0, _to_seconds(delay))
        timer_id = self._next_id
        self._next_id += 1
        self._timers.append(_TimerEntry(id=timer_id, due=self._time + sec, fn=fn))
        return timer_id

    def clear_timeout(self, timer_id: int) -> None:
        """Cancel a previously scheduled timer."""
        for timer in self._timers:
            if timer.id == timer_id:
                timer.cancelled = True
                return

    def flush(self) -> None:
        """Run queued microtasks, including microtasks they queue. Does not fire timers."""
        steps = 0
        while self._micro:
            steps += 1
            if steps > 100_000:
                raise RuntimeError("FakeClock microtasks did not settle")
            fn = self._micro.pop(0)
            fn()

    def drain(self) -> None:
        """Run every microtask and every timer whose due time is at or before now()."""
        self._settle(self._time)
        self._compact()

    def advance(self, seconds: float | int | timedelta) -> None:
        """Move time forward by seconds and run everything that comes due in due order."""
        sec = _to_seconds(seconds)
        target = self._time + sec
        self._settle(target)
        self._time = target
        self._compact()

    def _settle(self, limit: float) -> None:
        steps = 0
        while True:
            steps += 1
            if steps > 100_000:
                raise RuntimeError("FakeClock did not settle (possible reaction cycle)")
            if self._micro:
                fn = self._micro.pop(0)
                fn()
                continue
            timer = self._take_due(limit)
            if timer is None:
                return
            if timer.due > self._time:
                self._time = timer.due
            timer.fn()

    def _take_due(self, limit: float) -> _TimerEntry | None:
        best_idx = -1
        best: _TimerEntry | None = None
        for idx, timer in enumerate(self._timers):
            if timer.cancelled or timer.due > limit:
                continue
            if (
                best is None
                or timer.due < best.due
                or (timer.due == best.due and timer.id < best.id)
            ):
                best = timer
                best_idx = idx
        if best is None:
            return None
        self._timers.pop(best_idx)
        return best

    def _compact(self) -> None:
        if any(t.cancelled for t in self._timers):
            self._timers = [t for t in self._timers if not t.cancelled]
