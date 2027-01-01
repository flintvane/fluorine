"""Timing state and transitions for scheduled reactions."""

from __future__ import annotations

import math
from dataclasses import dataclass
from datetime import timedelta

from .errors import ReactiveException

INF = math.inf
NEG_INF = -math.inf


@dataclass(frozen=True, slots=True)
class Timing:
    """When a reaction may next run.

    start_at == inf means it is not queued.
    suspend_until == -inf means it is not suspended.
    The effective due time is max(start_at, suspend_until).
    """

    start_at: float
    suspend_until: float

    @property
    def effective_start(self) -> float:
        return max(self.start_at, self.suspend_until)

    @property
    def queued(self) -> bool:
        return self.start_at < INF

    @staticmethod
    def unscheduled() -> Timing:
        return Timing(INF, NEG_INF)

    def apply(self, change: TimingChange) -> Timing:
        start_at = change.start_at
        suspend_until = change.suspend_until
        if change.merge:
            start_at = min(self.start_at, start_at)
            suspend_until = max(suspend_until, self.suspend_until)
        return Timing(start_at, suspend_until)


@dataclass(frozen=True, slots=True)
class TimingChange:
    """A request to change a reaction's timing."""

    merge: bool
    start_at: float
    suspend_until: float

    @staticmethod
    def start_in(now: float, delay_seconds: float) -> TimingChange:
        return TimingChange(True, now + delay_seconds, NEG_INF)

    @staticmethod
    def suspend_for(now: float, delay_seconds: float) -> TimingChange:
        return TimingChange(True, INF, now + delay_seconds)

    @staticmethod
    def immediate() -> TimingChange:
        return TimingChange(False, NEG_INF, NEG_INF)

    @staticmethod
    def unschedule() -> TimingChange:
        return TimingChange(False, INF, NEG_INF)


def normalize_delay(delay: float | int | timedelta | None) -> float:
    """Validate and convert a delay to non-negative finite seconds."""
    if delay is None:
        return 0.0
    if isinstance(delay, timedelta):
        sec = delay.total_seconds()
    elif isinstance(delay, bool) or not isinstance(delay, (int, float)):
        raise ReactiveException("delay must be a non-negative finite number of seconds or timedelta")
    else:
        sec = float(delay)
    if not math.isfinite(sec) or sec < 0.0:
        raise ReactiveException("delay must be a non-negative finite number of seconds")
    return sec
