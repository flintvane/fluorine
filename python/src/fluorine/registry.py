"""Thread-safe registry of active schedulers."""

from __future__ import annotations

import threading
from typing import TYPE_CHECKING

if TYPE_CHECKING:
    from .scheduler import Scheduler

_lock = threading.Lock()
_schedulers: set[Scheduler] = set()


def register_scheduler(scheduler: Scheduler) -> None:
    with _lock:
        _schedulers.add(scheduler)


def unregister_scheduler(scheduler: Scheduler) -> None:
    with _lock:
        _schedulers.discard(scheduler)


def snapshot_schedulers() -> list[Scheduler]:
    with _lock:
        return list(_schedulers)
