"""ReactiveSet and SetVersion."""

from __future__ import annotations

import threading
from collections.abc import Iterable, Iterator
from dataclasses import dataclass
from typing import Any, Generic, TypeVar

from ._keys import EqKey, EqSet
from .errors import ReactiveException
from .reactive_list import ChangeKind
from .register import Register, Signal

T = TypeVar("T")


@dataclass(frozen=True, slots=True)
class SetChange(Generic[T]):
    kind: ChangeKind
    item: T


class SetVersion(Generic[T]):
    """Immutable snapshot of a ReactiveSet. Reading it records nothing."""

    __slots__ = ("_items",)

    def __init__(self, items: Any) -> None:
        self._items: EqSet = items.copy() if isinstance(items, EqSet) else EqSet(items)

    @property
    def count(self) -> int:
        return len(self._items)

    def __len__(self) -> int:
        return len(self._items)

    def contains(self, item: T) -> bool:
        return item in self._items

    def __contains__(self, item: object) -> bool:
        return item in self._items

    def __iter__(self) -> Iterator[T]:
        return iter(self._items)

    def diff(self, previous: SetVersion[T] | None) -> list[SetChange[T]]:
        if previous is self:
            return []
        old_items = [] if previous is None else list(previous._items)
        changes: list[SetChange[T]] = []
        for item in self._items:
            if item not in old_items:
                changes.append(SetChange(ChangeKind.ADDED, item))
        for item in old_items:
            if item not in self._items:
                changes.append(SetChange(ChangeKind.REMOVED, item))
        return changes

    def __repr__(self) -> str:
        return f"SetVersion({list(self._items)!r})"


class ReactiveSet(Register[SetVersion[T]], Generic[T]):
    """A reactive set with per-element presence and count subscriptions."""

    def __init__(self, items: Iterable[T] = (), *, name: str | None = None) -> None:
        self._items: EqSet = EqSet(items)
        self._col_lock = threading.RLock()
        self._count_signal = Signal()
        self._item_signals: dict[EqKey, Signal] = {}
        super().__init__(SetVersion(self._items), name=name)

    @property
    def value(self) -> SetVersion[T]:
        self.record_read()
        with self._col_lock:
            return self._value

    @value.setter
    def value(self, _ignored: Any) -> None:
        raise ReactiveException("ReactiveSet.value is read-only")

    def _get_item_signal(self, item: T) -> Signal:
        ek = EqKey(item)
        sig = self._item_signals.get(ek)
        if sig is None:
            sig = Signal()
            self._item_signals[ek] = sig
        return sig

    @property
    def count(self) -> int:
        self.record_read()
        with self._col_lock:
            return len(self._items)

    def __len__(self) -> int:
        return self.count

    def contains(self, item: T) -> bool:
        with self._col_lock:
            sig = self._get_item_signal(item)
        sig.record_read()
        with self._col_lock:
            return item in self._items

    def __contains__(self, item: object) -> bool:
        return self.contains(item)  # type: ignore[arg-type]

    def __iter__(self) -> Iterator[T]:
        return iter(self.value)

    def add(self, item: T) -> bool:
        to_trigger: list[Signal] = []
        with self._col_lock:
            if item in self._items:
                return False
            self._items.add(item)
            self._value = SetVersion(self._items)
            to_trigger.append(self._count_signal)
            if EqKey(item) in self._item_signals:
                to_trigger.append(self._item_signals[EqKey(item)])
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()
        return True

    def remove(self, item: T) -> bool:
        to_trigger: list[Signal] = []
        with self._col_lock:
            if item not in self._items:
                return False
            self._items.remove(item)
            self._value = SetVersion(self._items)
            to_trigger.append(self._count_signal)
            if EqKey(item) in self._item_signals:
                to_trigger.append(self._item_signals[EqKey(item)])
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()
        return True

    def clear(self) -> None:
        to_trigger: list[Signal] = []
        with self._col_lock:
            if not self._items:
                return
            old = list(self._items)
            self._items.clear()
            self._value = SetVersion(EqSet())
            to_trigger.append(self._count_signal)
            for item in old:
                if EqKey(item) in self._item_signals:
                    to_trigger.append(self._item_signals[EqKey(item)])
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()
