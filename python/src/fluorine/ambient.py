"""Context-local ambient state for the active scheduler and reaction.

Stored in contextvars so both threads and asyncio tasks see their own
current scheduler and recording reaction without relying on the GIL.
"""

from __future__ import annotations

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
recording_reaction: ContextVar[Reaction | None] = ContextVar(
    "fluorine_recording_reaction", default=None
)
