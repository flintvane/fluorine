"""Context-local ambient state for the active scheduler and reaction.

Stored in contextvars so both threads and asyncio tasks see their own
current scheduler and recording reaction without relying on the GIL.

Contextvars are copied into asyncio tasks and into copied contexts, so the
recording slot holds a per-run token rather than the reaction itself. The token
is deactivated when its run ends, and a read only records while the token is
active and the read happens on the thread and asyncio task that started the
run. Asynchronous work started inside a reaction therefore never records
(spec/semantics.md 10.2).
"""

from __future__ import annotations

import asyncio
import threading
from contextvars import ContextVar
from typing import TYPE_CHECKING

if TYPE_CHECKING:
    from .reaction import Reaction
    from .scheduler import Scheduler

current_scheduler: ContextVar[Scheduler | None] = ContextVar(
    "fluorine_current_scheduler", default=None
)
current_reaction: ContextVar[Reaction | None] = ContextVar(
    "fluorine_current_reaction", default=None
)


def _running_task() -> asyncio.Task[object] | None:
    try:
        return asyncio.current_task()
    except RuntimeError:  # no running event loop on this thread
        return None


class RunToken:
    """Identifies one activation of a reaction run on one thread and task."""

    __slots__ = ("reaction", "active", "thread_id", "task")

    def __init__(self, reaction: Reaction) -> None:
        self.reaction = reaction
        self.active = True
        self.thread_id = threading.get_ident()
        self.task = _running_task()

    def is_current(self) -> bool:
        """True while this run is active on the call stack that started it."""
        return (
            self.active
            and self.thread_id == threading.get_ident()
            and _running_task() is self.task
        )


recording_run: ContextVar[RunToken | None] = ContextVar(
    "fluorine_recording_run", default=None
)


def recording_reaction() -> Reaction | None:
    """The reaction recording reads on the current call stack, or None."""
    token = recording_run.get()
    if token is None or not token.is_current():
        return None
    return token.reaction
