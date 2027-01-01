"""Signals and registers (reactive cells)."""

from __future__ import annotations

import math
import threading
from collections.abc import Callable
from typing import TYPE_CHECKING, Any, Generic, TypeVar

from . import ambient
from .errors import ReactiveException

if TYPE_CHECKING:
    from .reaction import Reaction

T = TypeVar("T")


def default_equals(a: Any, b: Any) -> bool:
    """Default register equality: == with NaN == NaN treated as equal."""
    if a is b:
        return True
    if isinstance(a, float) and isinstance(b, float) and math.isnan(a) and math.isnan(b):
        return True
    return bool(a == b)


class Signal:
    """A signal with no stored value.

    Reading it subscribes the currently recording reaction.
    trigger_reactions() queues all subscribed reactions without running them inline.
    """

    def __init__(self, name: str | None = None) -> None:
        self.name: str | None = name
        self._lock = threading.Lock()
        self._listeners: set[Reaction] = set()

    def record_read(self) -> None:
        """Subscribe the currently recording reaction, if any."""
        rec = ambient.recording_reaction.get()
        if rec is not None:
            rec._subscribe(self)

    def trigger_reactions(self) -> None:
        """Queue every reaction subscribed to this signal. Nothing runs inline."""
        with self._lock:
            if not self._listeners:
                return
            listeners = list(self._listeners)
        for listener in listeners:
            listener.trigger()

    def _add_listener(self, reaction: Reaction) -> bool:
        with self._lock:
            if reaction in self._listeners:
                return False
            self._listeners.add(reaction)
            return True

    def _remove_listener(self, reaction: Reaction) -> bool:
        with self._lock:
            if reaction not in self._listeners:
                return False
            self._listeners.discard(reaction)
            return True


class Register(Signal, Generic[T]):
    """One reactive value and the reactions that have read it.

    Default equality is == with NaN == NaN treated as equal.
    Pass equals for custom value equality.
    """

    def __init__(
        self,
        initial: T = None,  # type: ignore[assignment]
        *,
        name: str | None = None,
        equals: Callable[[T, T], bool] | None = None,
    ) -> None:
        super().__init__(name=name)
        self._value: T = initial
        if equals is None:
            self._equals: Callable[[Any, Any], bool] = default_equals
        elif callable(equals):
            self._equals = equals
        else:
            raise ReactiveException("equals must be callable")
        self._value_lock = threading.RLock()

    @property
    def value(self) -> T:
        """The current value. Reading subscribes the active recording reaction."""
        self.record_read()
        with self._value_lock:
            return self._value

    @value.setter
    def value(self, new_value: T) -> None:
        """Store new_value and trigger readers when it differs from the current value."""
        self.set_value(new_value)

    def set_value(self, new_value: T) -> bool:
        """Write new_value without recording a read. Returns True if stored."""
        changed, _ = self._write(new_value)
        return changed

    def exchange(self, new_value: T) -> tuple[bool, T]:
        """Write new_value without recording a read.

        Returns (changed, old_value).
        """
        return self._write(new_value)

    def _write(self, new_value: T) -> tuple[bool, T]:
        """Compare first; store only when different; trigger only after store."""
        with self._value_lock:
            snapshot = self._value
            if self._equals(new_value, snapshot):
                return (False, snapshot)
            self._value = new_value
        self.trigger_reactions()
        return (True, snapshot)

    def __repr__(self) -> str:
        label = f" {self.name!r}" if self.name else ""
        return f"Register{label}({self._value!r})"
