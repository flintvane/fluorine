"""Reactions and reentrant pause scopes."""

from __future__ import annotations

import threading
from collections.abc import Callable
from datetime import timedelta
from types import TracebackType
from typing import TYPE_CHECKING, Any, TypeVar, overload

from . import ambient
from .errors import ReactiveException
from .reactive import safe_invoke
from .timing import Timing, TimingChange, normalize_delay

if TYPE_CHECKING:
    from .reactor import Reactor
    from .register import Signal
    from .scheduler import Scheduler, _QueuedItem

T = TypeVar("T")


class PauseScope:
    """Disposable context manager returned by Reaction.pause().

    Bound to the reaction run that created it. Disposing twice, or disposing
    after that run has ended, is a no-op.
    """

    def __init__(self, on_dispose: Callable[[], None] | None = None) -> None:
        self._on_dispose = on_dispose
        self._disposed = False

    def dispose(self) -> None:
        if self._disposed:
            return
        self._disposed = True
        if self._on_dispose is not None:
            self._on_dispose()

    def __enter__(self) -> PauseScope:
        return self

    def __exit__(
        self,
        exc_type: type[BaseException] | None,
        exc_val: BaseException | None,
        exc_tb: TracebackType | None,
    ) -> None:
        self.dispose()


_NOOP_SCOPE = PauseScope(None)
_NOOP_SCOPE._disposed = True


class _ReactionMeta(type):
    @property
    def is_recording(cls) -> bool:
        """True while a reaction is running and recording reads."""
        return ambient.recording_reaction() is not None

    @property
    def current(cls) -> Reaction | None:
        """The currently running reaction (whether paused or recording), or None."""
        return ambient.current_reaction.get()


class Reaction(metaclass=_ReactionMeta):
    """A reactive computation owned by a Reactor."""

    def __init__(
        self,
        reactor: Reactor,
        name: str | None,
        action: Callable[[], Any],
    ) -> None:
        self._reactor: Reactor = reactor
        self._scheduler: Scheduler = reactor.scheduler
        self.name: str | None = name
        self._action: Callable[[], Any] = action
        self._disposed: bool = False
        self._generation: int = 0
        self._subscriptions: dict[Signal, int] = {}
        self._sub_lock = threading.Lock()
        self._timing: Timing = Timing.unscheduled()
        self._heap_item: _QueuedItem | None = None
        self._keep_alive: bool = reactor.keep_alive

    @property
    def is_disposed(self) -> bool:
        return self._disposed

    @property
    def reactor(self) -> Reactor:
        return self._reactor

    @property
    def scheduler(self) -> Scheduler:
        return self._scheduler

    def __repr__(self) -> str:
        return f"Reaction({self.name!r})" if self.name else "Reaction()"

    @overload
    @staticmethod
    def pause() -> PauseScope: ...

    @overload
    @staticmethod
    def pause(fn: Callable[[], T]) -> T: ...

    @staticmethod
    def pause(fn: Callable[[], T] | None = None) -> PauseScope | T:
        """Pause dependency recording for the current reaction run.

        - Reaction.pause() returns a reentrant context manager / disposable scope.
        - Reaction.pause(fn) runs fn() with recording paused and returns its value.
        """
        if fn is None:
            return _pause_recording()
        if not callable(fn):
            raise TypeError("pause expects a callable or no arguments")
        scope = _pause_recording()
        try:
            return fn()
        finally:
            scope.dispose()

    @staticmethod
    def run_after(delay: float | int | timedelta) -> None:
        """Schedule the currently running reaction to run again after delay seconds."""
        delay_sec = normalize_delay(delay)
        reaction = ambient.current_reaction.get()
        if reaction is None:
            return
        reaction.trigger(delay_sec)

    @staticmethod
    def run_not_before(delay: float | int | timedelta) -> None:
        """Hold the currently running reaction from running again until delay seconds from now."""
        delay_sec = normalize_delay(delay)
        reaction = ambient.current_reaction.get()
        if reaction is None:
            return
        reaction.suspend(delay_sec)

    def trigger(self, delay: float | int | timedelta = 0.0) -> None:
        """Queue this reaction to run (optionally after delay seconds).

        A later trigger can move an already-queued run earlier, never later.
        """
        delay_sec = normalize_delay(delay)
        if self._disposed:
            return
        now = self._scheduler.now()
        self._scheduler._requeue(self, TimingChange.start_in(now, delay_sec))

    def suspend(self, delay: float | int | timedelta) -> None:
        """Prevent this reaction from running before delay seconds from now.

        Does not queue a run by itself. A trigger arriving during the hold still counts.
        """
        delay_sec = normalize_delay(delay)
        if self._disposed:
            return
        now = self._scheduler.now()
        self._scheduler._requeue(self, TimingChange.suspend_for(now, delay_sec))

    def execute(self) -> None:
        """Run this reaction inline on its scheduler (only when not currently recording)."""
        self._scheduler.execute(self)

    def dispose(self) -> None:
        """Drop all subscriptions immediately, cancel any queued run, and detach from reactor."""
        if self._disposed:
            return
        self._disposed = True
        self._unsubscribe_all()
        self._scheduler._unschedule(self)
        self._reactor._remove(self)

    def _subscribe(self, signal: Signal) -> None:
        if self._disposed:
            return
        with self._sub_lock:
            if self._disposed:
                return
            prev = self._subscriptions.get(signal)
            self._subscriptions[signal] = self._generation
        if prev is None:
            signal._add_listener(self)

    def _unsubscribe_stale(self, keep_generation: int) -> None:
        with self._sub_lock:
            stale = [sig for sig, gen in self._subscriptions.items() if gen < keep_generation]
            for sig in stale:
                del self._subscriptions[sig]
        for sig in stale:
            sig._remove_listener(self)

    def _unsubscribe_all(self) -> None:
        with self._sub_lock:
            sigs = list(self._subscriptions.keys())
            self._subscriptions.clear()
        for sig in sigs:
            sig._remove_listener(self)

    def _run(self) -> None:
        if self._disposed:
            return
        self._generation += 1
        gen = self._generation
        tok_cur = ambient.current_reaction.set(self)
        token = ambient.RunToken(self)
        tok_rec = ambient.recording_run.set(token)
        try:
            safe_invoke(self._action)
        finally:
            token.active = False
            ambient.recording_run.reset(tok_rec)
            ambient.current_reaction.reset(tok_cur)
            if self._disposed:
                self._unsubscribe_all()
            else:
                self._unsubscribe_stale(gen)

    def _nested_run(self, already_outer: bool) -> None:
        """Run inline. Executing a reaction that is already running (paused) merges into
        that outer run: the lambda runs again, and dependencies read by either invocation
        belong to the same run."""
        if self._disposed:
            return
        if not already_outer:
            self._run()
            return
        tok_cur = ambient.current_reaction.set(self)
        token = ambient.RunToken(self)
        tok_rec = ambient.recording_run.set(token)
        try:
            safe_invoke(self._action)
        finally:
            token.active = False
            ambient.recording_run.reset(tok_rec)
            ambient.current_reaction.reset(tok_cur)


def _pause_recording() -> PauseScope:
    token = ambient.recording_run.get()
    if token is None or not token.is_current():
        return _NOOP_SCOPE
    rec = token.reaction
    gen = rec._generation
    ambient.recording_run.set(None)

    def _resume() -> None:
        # Only resume if we are still in the exact same reaction run.
        if (
            ambient.current_reaction.get() is rec
            and rec._generation == gen
            and not rec._disposed
        ):
            ambient.recording_run.set(token)

    return PauseScope(_resume)
