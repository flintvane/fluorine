"""ReactiveList, ListVersion, ChangeKind, and diff helpers."""

from __future__ import annotations

import threading
from collections.abc import Callable, Iterable, Iterator
from dataclasses import dataclass
from enum import Enum
from typing import Any, Generic, TypeVar

from ._keys import check_index
from .errors import ReactiveException
from .register import Register, Signal, default_equals

T = TypeVar("T")


class ChangeKind(str, Enum):
    """Kind of change reported by collection snapshot diff() methods."""

    ADDED = "added"
    REMOVED = "removed"
    UPDATED = "updated"


@dataclass(frozen=True, slots=True)
class ListChange(Generic[T]):
    kind: ChangeKind
    index: int
    value: T | None = None
    old_value: T | None = None


class ListVersion(Generic[T]):
    """Immutable snapshot of a ReactiveList. Reading it records no dependencies."""

    __slots__ = ("_items", "_equals", "_owner")

    def __init__(
        self,
        items: tuple[T, ...],
        equals: Callable[[T, T], bool] = default_equals,
    ) -> None:
        object.__setattr__(self, "_owner", None)
        object.__setattr__(self, "_items", items)
        object.__setattr__(self, "_equals", equals)


    @property
    def count(self) -> int:
        return len(self._items)

    def __len__(self) -> int:
        return len(self._items)

    def __iter__(self) -> Iterator[T]:
        return iter(self._items)

    def __getitem__(self, index: int) -> T:
        if index < 0 or index >= len(self._items):
            raise IndexError("list index out of range")
        return self._items[index]

    def at(self, index: int) -> T:
        return self[index]

    def get(self, index: int) -> T:
        return self[index]

    def contains(self, item: T) -> bool:
        return any(self._equals(x, item) for x in self._items)

    def __contains__(self, item: object) -> bool:
        return self.contains(item)  # type: ignore[arg-type]

    def index_of(self, item: T) -> int:
        for i, x in enumerate(self._items):
            if self._equals(x, item):
                return i
        return -1

    def diff(self, previous: ListVersion[T] | None) -> list[ListChange[T]]:
        """Compute positional changes from previous to this snapshot."""
        if previous is self:
            return []
        if previous is not None and not isinstance(previous, ListVersion):
            raise TypeError("diff expects a picture, or None")
        old_items = () if previous is None else previous._items
        new_items = self._items
        changes: list[ListChange[T]] = []
        common = min(len(old_items), len(new_items))
        for i in range(common):
            if not self._equals(old_items[i], new_items[i]):
                changes.append(ListChange(ChangeKind.UPDATED, i, new_items[i], old_items[i]))
        for i in range(common, len(new_items)):
            changes.append(ListChange(ChangeKind.ADDED, i, new_items[i], None))
        for i in range(common, len(old_items)):
            changes.append(ListChange(ChangeKind.REMOVED, i, None, old_items[i]))
        return changes

    def __repr__(self) -> str:
        return f"ListVersion({list(self._items)!r})"



    def __setattr__(self, name: str, value: Any) -> None:
        raise AttributeError(f"{type(self).__name__} is frozen")

    def __delattr__(self, name: str) -> None:
        raise AttributeError(f"{type(self).__name__} is frozen")

class ReactiveList(Register[ListVersion[T]], Generic[T]):
    """A reactive list with per-index, per-element-presence, and count subscriptions.

    Negative indices raise IndexError without recording. Indices >= len record
    that position before raising IndexError, so a later write filling that slot
    triggers the reaction.
    """
    Version = ListVersion

    def _picture(self, picture: ListVersion) -> ListVersion:
        object.__setattr__(picture, "_owner", self)
        return picture

    def __init__(
        self,
        items: Iterable[T] = (),
        *,
        name: str | None = None,
        equals: Callable[[T, T], bool] | None = None,
    ) -> None:
        eq = default_equals if equals is None else equals
        if not callable(eq):
            raise ReactiveException("equals must be callable")
        self._item_equals: Callable[[Any, Any], bool] = eq
        self._items: list[T] = list(items)
        self._col_lock = threading.RLock()
        self._count_signal = Signal()
        self._index_signals: dict[int, Signal] = {}
        self._presence_signals: list[tuple[T, Signal]] = []
        super().__init__(ListVersion(tuple(self._items), eq), name=name)
        self._picture(self._value)

    @property
    def value(self) -> ListVersion[T]:
        self.record_read()
        with self._col_lock:
            return self._value

    @value.setter
    def value(self, _ignored: Any) -> None:
        raise ReactiveException("ReactiveList.value is read-only; mutate the list with its methods")

    def _get_index_signal(self, index: int) -> Signal:
        sig = self._index_signals.get(index)
        if sig is None:
            sig = Signal()
            self._index_signals[index] = sig
        return sig

    def _get_presence_signal(self, item: T) -> Signal:
        for key, sig in self._presence_signals:
            if self._item_equals(key, item):
                return sig
        sig = Signal()
        self._presence_signals.append((item, sig))
        return sig

    def _presence_signals_to_fire(self, old_items: list[T], new_items: list[T]) -> list[Signal]:
        if not self._presence_signals:
            return []
        to_fire: list[Signal] = []
        for key, sig in self._presence_signals:
            was = any(self._item_equals(x, key) for x in old_items)
            now = any(self._item_equals(x, key) for x in new_items)
            if was != now:
                to_fire.append(sig)
        return to_fire

    def _shifted_index_signals(self, old_items: list[T], new_items: list[T]) -> list[Signal]:
        """Index watches whose slot now holds a different value (or lost/gained one)."""
        out: list[Signal] = []
        for idx, sig in self._index_signals.items():
            old_has = idx < len(old_items)
            new_has = idx < len(new_items)
            if not old_has and not new_has:
                continue
            if old_has != new_has or not self._item_equals(old_items[idx], new_items[idx]):
                out.append(sig)
        return out

    @property
    def count(self) -> int:
        self.record_read()
        with self._col_lock:
            return len(self._items)

    def __len__(self) -> int:
        return self.count

    def at(self, index: int) -> T:
        check_index(index)
        with self._col_lock:
            sig = self._get_index_signal(index)
        sig.record_read()
        with self._col_lock:
            if index >= len(self._items):
                raise IndexError("list index out of range")
            return self._items[index]

    def __getitem__(self, index: int) -> T:
        return self.at(index)

    def __setitem__(self, index: int, value: T) -> None:
        self.set_at(index, value)

    def set_at(self, index: int, value: T) -> bool:
        check_index(index)
        to_trigger: list[Signal] = []
        with self._col_lock:
            if index >= len(self._items):
                raise IndexError("list index out of range")
            if self._item_equals(self._items[index], value):
                return False
            old_items = list(self._items)
            self._items[index] = value
            self._value = self._picture(ListVersion(tuple(self._items), self._item_equals))
            if index in self._index_signals:
                to_trigger.append(self._index_signals[index])
            to_trigger.extend(self._presence_signals_to_fire(old_items, self._items))
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()
        return True

    def contains(self, item: T) -> bool:
        with self._col_lock:
            sig = self._get_presence_signal(item)
        sig.record_read()
        with self._col_lock:
            return any(self._item_equals(x, item) for x in self._items)

    def __contains__(self, item: object) -> bool:
        return self.contains(item)  # type: ignore[arg-type]

    def index_of(self, item: T) -> int:
        self.record_read()
        with self._col_lock:
            for i, x in enumerate(self._items):
                if self._item_equals(x, item):
                    return i
            return -1

    def __iter__(self) -> Iterator[T]:
        return iter(self.value)

    def append(self, item: T) -> None:
        to_trigger: list[Signal] = []
        with self._col_lock:
            old_items = list(self._items)
            idx = len(self._items)
            self._items.append(item)
            self._value = self._picture(ListVersion(tuple(self._items), self._item_equals))
            to_trigger.append(self._count_signal)
            if idx in self._index_signals:
                to_trigger.append(self._index_signals[idx])
            to_trigger.extend(self._presence_signals_to_fire(old_items, self._items))
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()

    def add(self, item: T) -> None:
        self.append(item)

    def insert(self, index: int, item: T) -> None:
        check_index(index)
        to_trigger: list[Signal] = []
        with self._col_lock:
            if index > len(self._items):
                raise IndexError("list index out of range")
            old_items = list(self._items)
            self._items.insert(index, item)
            self._value = self._picture(ListVersion(tuple(self._items), self._item_equals))
            to_trigger.append(self._count_signal)
            to_trigger.extend(self._shifted_index_signals(old_items, self._items))
            to_trigger.extend(self._presence_signals_to_fire(old_items, self._items))
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()

    def remove_at(self, index: int) -> T:
        check_index(index)
        to_trigger: list[Signal] = []
        with self._col_lock:
            if index >= len(self._items):
                raise IndexError("list index out of range")
            old_items = list(self._items)
            removed = self._items.pop(index)
            self._value = self._picture(ListVersion(tuple(self._items), self._item_equals))
            to_trigger.append(self._count_signal)
            to_trigger.extend(self._shifted_index_signals(old_items, self._items))
            to_trigger.extend(self._presence_signals_to_fire(old_items, self._items))
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()
        return removed

    def pop(self, index: int = -1) -> T:
        """Remove and return the item at index (default the last item).

        Like Python's list.pop, negative indexes count from the end, so -1 is the
        last item and -len(self) the first. An index outside the list raises
        IndexError. This differs from at() and indexing, which reject negative
        indexes to match the JavaScript port.
        """
        if isinstance(index, bool) or not isinstance(index, int):
            raise TypeError("index must be an integer")
        with self._col_lock:
            n = len(self._items)
            if n == 0:
                raise IndexError("pop from empty list")
            if index < 0:
                index += n
            if index < 0 or index >= n:
                raise IndexError("pop index out of range")
        return self.remove_at(index)

    def remove(self, item: T) -> bool:
        with self._col_lock:
            for i, x in enumerate(self._items):
                if self._item_equals(x, item):
                    self.remove_at(i)
                    return True
            return False

    def clear(self) -> None:
        to_trigger: list[Signal] = []
        with self._col_lock:
            if not self._items:
                return
            old_items = list(self._items)
            self._items.clear()
            self._value = self._picture(ListVersion((), self._item_equals))
            to_trigger.append(self._count_signal)
            to_trigger.extend(self._shifted_index_signals(old_items, self._items))
            to_trigger.extend(self._presence_signals_to_fire(old_items, self._items))
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()

    def set_value(self, _new_value: Any) -> bool:
        raise TypeError('Use set_at(index, value) to replace a list element.')

    def exchange(self, _new_value: Any) -> tuple[bool, Any]:
        raise TypeError('Use set_at(index, value) to replace a list element.')
