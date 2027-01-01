"""Reactors: lifetime scopes owning reactions on a scheduler."""

from __future__ import annotations

import threading
from collections.abc import Callable
from datetime import timedelta
from types import TracebackType
from typing import Any, TypeVar, overload

from . import ambient
from .errors import ReactiveException
from .reaction import Reaction
from .register import Register
from .scheduler import Scheduler

T = TypeVar("T")


def reactive(
    fn: Callable[..., Any] | None = None,
    *,
    name: str | None = None,
) -> Any:
    """Mark a method on a class so Reactor.add_reactive_methods wires it as a reaction.

    Can be used as @reactive or @reactive(name="custom").
    """
    def _decorate(func: Callable[..., Any]) -> Callable[..., Any]:
        func._fluorine_reactive = True  # type: ignore[attr-defined]
        func._fluorine_reactive_name = name  # type: ignore[attr-defined]
        return func

    if fn is not None:
        return _decorate(fn)
    return _decorate


class Reactor:
    """Owns a group of Reaction instances on a single Scheduler.

    Pass keep_alive=False to create a weak reactor: the scheduler holds it weakly,
    so it can be garbage-collected once nothing references it (other than live registers
    its reactions are subscribed to). Queued runs do not keep a weak reactor alive.
    """

    def __init__(
        self,
        scheduler: Scheduler | None = None,
        *,
        keep_alive: bool = True,
    ) -> None:
        resolved = scheduler or ambient.current_scheduler.get() or Scheduler.default
        if resolved is None:
            raise ReactiveException("A reactor requires a scheduler.")
        self._scheduler: Scheduler = resolved
        self._keep_alive: bool = bool(keep_alive)
        self._lock = threading.RLock()
        self._reactions: set[Reaction] = set()
        self._disposed: bool = False
        if not self._scheduler._try_add_reactor(self):
            self._disposed = True

    @property
    def scheduler(self) -> Scheduler:
        return self._scheduler

    @property
    def keep_alive(self) -> bool:
        return self._keep_alive

    @property
    def is_disposed(self) -> bool:
        return self._disposed

    def queue(
        self,
        action: Callable[[], Any] | None,
        delay: float | int | timedelta = 0.0,
    ) -> None:
        """Queue action on this reactor's scheduler.

        Does nothing if this reactor is disposed. Work queued before disposal still runs.
        """
        if self._disposed:
            return
        self._scheduler.queue(action, delay=delay)

    def run(self, action: Callable[[], T] | None) -> T | None:
        """Run action on this reactor's scheduler and return its result."""
        return self._scheduler.run(action)

    @overload
    def add(self, action: Callable[[], Any] | None, *, name: str | None = None) -> Reaction | None: ...

    @overload
    def add(self, name: str, action: Callable[[], Any] | None) -> Reaction | None: ...

    def add(
        self,
        first: Callable[[], Any] | str | None,
        second: Callable[[], Any] | None = None,
        *,
        name: str | None = None,
    ) -> Reaction | None:
        """Create a reaction owned by this reactor and queue its first run.

        Accepts add(fn), add(fn, name="..."), or add("...", fn).
        Returns None if this reactor is disposed or its scheduler is shutting down.
        """
        action: Callable[[], Any] | None
        rx_name: str | None
        if isinstance(first, str):
            rx_name = first
            action = second
        elif first is None or callable(first):
            action = first
            rx_name = name
        else:
            raise TypeError("add requires a callable or (name, callable)")

        if rx_name is not None and not isinstance(rx_name, str):
            raise TypeError("add name must be a string")

        with self._lock:
            if self._disposed or self._scheduler.is_finishing:
                return None
            fn: Callable[[], Any] = action if callable(action) else (lambda: None)
            reaction = Reaction(self, rx_name, fn)
            self._reactions.add(reaction)
        reaction.trigger()
        return reaction

    def computed(
        self,
        register: Register[T],
        fn: Callable[[], T] | None,
        *,
        dispose_old: bool = False,
        name: str | None = None,
    ) -> Reaction | None:
        """Keep register equal to the value returned by fn.

        The first run is queued. Readers of register run only when the result changes.
        When dispose_old=True, a replaced value with a dispose() method is disposed
        after the new value is stored.
        """
        if not isinstance(register, Register):
            raise ReactiveException("computed requires a Register")
        if _is_collection(register):
            raise ReactiveException(
                "computed requires a plain Register; a reactive collection has a read-only value"
            )

        def _compute() -> None:
            result: Any = fn() if callable(fn) else None
            if not dispose_old:
                register.set_value(result)
                return
            changed, old_value = register.exchange(result)
            if changed and old_value is not None:
                disp = getattr(old_value, "dispose", None)
                if callable(disp):
                    disp()

        return self.add(_compute, name=name)

    def when(
        self,
        condition: Callable[[], Any],
        action: Callable[[], Any] | None = None,
        *,
        name: str | None = None,
    ) -> None:
        """Wait until condition() is truthy, then run action() once and dispose the wait.

        The first check is always queued, never inline. Before action runs, the waiting
        reaction is disposed so later changes never re-run it, and action runs paused.
        """
        if not callable(condition):
            raise TypeError("when requires a callable condition")
        holder: list[Reaction | None] = [None]

        def _check() -> None:
            if not condition():
                return
            rx = holder[0]
            if rx is not None:
                rx.dispose()
            if action is not None:
                Reaction.pause(action)

        holder[0] = self.add(_check, name=name)

    def add_reactive_methods(self, obj: Any) -> list[Reaction]:
        """Wire all @reactive-decorated methods on obj into this reactor.

        Call after obj.__init__ has finished initializing its registers.
        """
        added: list[Reaction] = []
        seen: set[str] = set()
        for cls in type(obj).__mro__:
            for attr_name, raw in cls.__dict__.items():
                if attr_name in seen:
                    continue
                if getattr(raw, "_fluorine_reactive", False):
                    seen.add(attr_name)
                    rx_name = getattr(raw, "_fluorine_reactive_name", None) or attr_name
                    bound = getattr(obj, attr_name)
                    rx = self.add(bound, name=rx_name)
                    if rx is not None:
                        added.append(rx)
        return added

    def clear(self) -> None:
        """Dispose every reaction owned by this reactor. The reactor remains usable."""
        with self._lock:
            snapshot = list(self._reactions)
        for reaction in snapshot:
            reaction.dispose()

    def dispose(self) -> None:
        """Dispose every reaction and detach this reactor from its scheduler."""
        self._dispose_core(from_shutdown=False)

    def _dispose_from_shutdown(self) -> None:
        self._dispose_core(from_shutdown=True)

    def _dispose_core(self, *, from_shutdown: bool) -> None:
        with self._lock:
            if self._disposed and not from_shutdown:
                return
            self._disposed = True
            snapshot = list(self._reactions)
            self._reactions.clear()
        for reaction in snapshot:
            reaction.dispose()
        self._scheduler._remove_reactor(self)

    def _remove(self, reaction: Reaction) -> None:
        with self._lock:
            self._reactions.discard(reaction)

    def __enter__(self) -> Reactor:
        return self

    def __exit__(
        self,
        exc_type: type[BaseException] | None,
        exc_val: BaseException | None,
        exc_tb: TracebackType | None,
    ) -> None:
        self.dispose()


def _is_collection(register: Any) -> bool:
    """True for the reactive collections, which subclass Register but have a read-only value."""
    from .reactive_array import ReactiveArray
    from .reactive_dictionary import ReactiveDictionary
    from .reactive_hashed_dictionary import ReactiveHashedDictionary
    from .reactive_hashed_set import ReactiveHashedSet
    from .reactive_list import ReactiveList
    from .reactive_multi_dictionary import ReactiveMultiDictionary
    from .reactive_queue import ReactiveQueue
    from .reactive_set import ReactiveSet
    from .reactive_sorted_dictionary import ReactiveSortedDictionary
    from .reactive_sorted_set import ReactiveSortedSet

    return isinstance(
        register,
        (
            ReactiveArray,
            ReactiveDictionary,
            ReactiveHashedDictionary,
            ReactiveHashedSet,
            ReactiveList,
            ReactiveMultiDictionary,
            ReactiveQueue,
            ReactiveSet,
            ReactiveSortedDictionary,
            ReactiveSortedSet,
        ),
    )
