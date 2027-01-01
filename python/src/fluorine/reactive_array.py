"""ReactiveArray and ArrayVersion: fixed-length reactive array."""

from __future__ import annotations

import threading
from collections.abc import Callable, Iterable, Iterator
from typing import Any, Generic, TypeVar

from ._keys import check_index
from .errors import ReactiveException
from .reactive_list import ChangeKind, ListChange
from .register import Register, Signal, default_equals

T = TypeVar("T")


class ArrayVersion(Generic[T]):
    """Immutable snapshot of a ReactiveArray. Reading it records nothing."""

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
            raise IndexError("array index out of range")
        return self._items[index]

    def at(self, index: int) -> T:
        return self[index]

    def diff(self, previous: ArrayVersion[T] | None) -> list[ListChange[T]]:
        if previous is self:
            return []
        if previous is not None and not isinstance(previous, ArrayVersion):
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
        return f"ArrayVersion({list(self._items)!r})"



    def __setattr__(self, name: str, value: Any) -> None:
        raise AttributeError(f"{type(self).__name__} is frozen")

    def __delattr__(self, name: str) -> None:
        raise AttributeError(f"{type(self).__name__} is frozen")

class ReactiveArray(Register[ArrayVersion[T]], Generic[T]):
    """A fixed-length reactive array with per-index subscriptions."""
    Version = ArrayVersion

    def _picture(self, picture: ArrayVersion) -> ArrayVersion:
        object.__setattr__(picture, "_owner", self)
        return picture

    def __init__(
        self,
        size_or_items: int | Iterable[T],
        *,
        fill: T = None,  # type: ignore[assignment]
        name: str | None = None,
        equals: Callable[[T, T], bool] | None = None,
    ) -> None:
        eq = default_equals if equals is None else equals
        if not callable(eq):
            raise ReactiveException("equals must be callable")
        self._item_equals: Callable[[Any, Any], bool] = eq
        if isinstance(size_or_items, int) and not isinstance(size_or_items, bool):
            if size_or_items < 0:
                raise ValueError("size must be non-negative")
            self._items: list[T] = [fill] * size_or_items
        else:
            self._items = list(size_or_items)
        self._col_lock = threading.RLock()
        self._index_signals: dict[int, Signal] = {}
        super().__init__(ArrayVersion(tuple(self._items), eq), name=name)
        self._picture(self._value)

    @property
    def value(self) -> ArrayVersion[T]:
        self.record_read()
        with self._col_lock:
            return self._value

    @value.setter
    def value(self, _ignored: Any) -> None:
        raise ReactiveException("ReactiveArray.value is read-only")

    @property
    def count(self) -> int:
        return len(self._items)

    def __len__(self) -> int:
        return len(self._items)

    def _get_index_signal(self, index: int) -> Signal:
        sig = self._index_signals.get(index)
        if sig is None:
            sig = Signal()
            self._index_signals[index] = sig
        return sig

    def at(self, index: int) -> T:
        check_index(index)
        with self._col_lock:
            sig = self._get_index_signal(index)
        sig.record_read()
        with self._col_lock:
            if index >= len(self._items):
                raise IndexError("array index out of range")
            return self._items[index]

    def __getitem__(self, index: int) -> T:
        return self.at(index)

    def __setitem__(self, index: int, value: T) -> None:
        self.set_at(index, value)

    def set_at(self, index: int, value: T) -> bool:
        check_index(index)
        sig: Signal | None = None
        with self._col_lock:
            if index >= len(self._items):
                raise IndexError("array index out of range")
            if self._item_equals(self._items[index], value):
                return False
            self._items[index] = value
            self._value = self._picture(ArrayVersion(tuple(self._items), self._item_equals))
            sig = self._index_signals.get(index)
        if sig is not None:
            sig.trigger_reactions()
        self.trigger_reactions()
        return True

    def __iter__(self) -> Iterator[T]:
        return iter(self.value)

    def set_value(self, _new_value: Any) -> bool:
        raise TypeError('Use set_at(index, value) to replace an array slot.')

    def exchange(self, _new_value: Any) -> tuple[bool, Any]:
        raise TypeError('Use set_at(index, value) to replace an array slot.')
