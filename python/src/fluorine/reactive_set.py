"""ReactiveSet and SetVersion."""

from __future__ import annotations

import threading
from collections.abc import Iterable, Iterator
from dataclasses import dataclass
from typing import Any, Generic, TypeVar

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

    def __init__(self, items: frozenset[T]) -> None:
        self._items: frozenset[T] = items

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
        old_set = frozenset() if previous is None else previous._items
        changes: list[SetChange[T]] = []
        for item in self._items - old_set:
            changes.append(SetChange(ChangeKind.ADDED, item))
        for item in old_set - self._items:
            changes.append(SetChange(ChangeKind.REMOVED, item))
        return changes

    def __repr__(self) -> str:
        return f"SetVersion({set(self._items)!r})"


class ReactiveSet(Register[SetVersion[T]], Generic[T]):
    """A reactive set with per-element presence and count subscriptions."""

    def __init__(self, items: Iterable[T] = (), *, name: str | None = None) -> None:
        self._items: set[T] = set(items)
        self._col_lock = threading.RLock()
        self._count_signal = Signal()
        self._item_signals: dict[T, Signal] = {}
        super().__init__(SetVersion(frozenset(self._items)), name=name)

    @property
    def value(self) -> SetVersion[T]:
        self.record_read()
        with self._col_lock:
            return self._value

    @value.setter
    def value(self, _ignored: Any) -> None:
        raise ReactiveException("ReactiveSet.value is read-only")

    def _get_item_signal(self, item: T) -> Signal:
        sig = self._item_signals.get(item)
        if sig is None:
            sig = Signal()
            self._item_signals[item] = sig
        return sig

    @property
    def count(self) -> int:
        self._count_signal.record_read()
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
            self._value = SetVersion(frozenset(self._items))
            to_trigger.append(self._count_signal)
            if item in self._item_signals:
                to_trigger.append(self._item_signals[item])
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
            self._value = SetVersion(frozenset(self._items))
            to_trigger.append(self._count_signal)
            if item in self._item_signals:
                to_trigger.append(self._item_signals[item])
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
            self._value = SetVersion(frozenset())
            to_trigger.append(self._count_signal)
            for item in old:
                if item in self._item_signals:
                    to_trigger.append(self._item_signals[item])
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()
