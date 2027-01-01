from __future__ import annotations

import pytest

from fluorine import Reactive, Scheduler
from fluorine.registry import snapshot_schedulers


@pytest.fixture(autouse=True)
def _clean_fluorine_state():
    yield
    Reactive.unhandled_exception = None
    Scheduler.default = None
    Scheduler.set_clock(None)
    for sched in snapshot_schedulers():
        sched.shutdown()
        if sched._uses_thread:
            sched.wait_finished(timeout=2.0)
