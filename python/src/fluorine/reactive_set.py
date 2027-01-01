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

    __slots__ = ("_items", "_owner")

    def __init__(self, items: Any) -> None:
        object.__setattr__(self, "_owner", None)
        object.__setattr__(self, "_items", items.copy() if isinstance(items, EqSet) else EqSet(items))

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
        if previous is not None and (
            not isinstance(previous, SetVersion) or previous._owner is not self._owner
        ):
            raise ReactiveException("diff expects a picture from the same collection, or None")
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



    def __setattr__(self, name: str, value: Any) -> None:
        raise AttributeError(f"{type(self).__name__} is frozen")

    def __delattr__(self, name: str) -> None:
        raise AttributeError(f"{type(self).__name__} is frozen")

class ReactiveSet(Register[SetVersion[T]], Generic[T]):
    """A reactive set with per-element presence and count subscriptions."""
    Version = SetVersion

    def _picture(self, picture: SetVersion) -> SetVersion:
        object.__setattr__(picture, "_owner", self)
        return picture

    def __init__(self, items: Iterable[T] = (), *, name: str | None = None) -> None:
        self._items: EqSet = EqSet(items)
        self._col_lock = threading.RLock()
        self._count_signal = Signal()
        self._item_signals: dict[EqKey, Signal] = {}
        super().__init__(SetVersion(self._items), name=name)
        self._picture(self._value)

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
            self._value = self._picture(SetVersion(self._items))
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
            self._value = self._picture(SetVersion(self._items))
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
            self._value = self._picture(SetVersion(EqSet()))
            to_trigger.append(self._count_signal)
            for item in old:
                if EqKey(item) in self._item_signals:
                    to_trigger.append(self._item_signals[EqKey(item)])
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()

    def set(self, items: Iterable[T]) -> bool:
        """Make the contents equal to items in one write. Stored instances of elements that remain are kept."""
        from ._bulk import require_iterable

        incoming = EqSet(require_iterable(items, "items"))
        to_trigger: list[Signal] = []
        with self._col_lock:
            old = self._items
            removed = [x for x in old if x not in incoming]
            added = [x for x in incoming if x not in old]
            if not removed and not added:
                return False
            nxt = EqSet()
            for x in old:
                if x in incoming:
                    nxt.add(x)
            for x in added:
                nxt.add(x)
            self._items = nxt
            self._value = self._picture(SetVersion(self._items))
            for x in removed + added:
                if EqKey(x) in self._item_signals:
                    to_trigger.append(self._item_signals[EqKey(x)])
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()
        return True

    def apply(self, changes: Iterable[Any]) -> bool:
        """Apply removed, then added, then updated changes as one write."""
        from ._bulk import field, kind_of, require_iterable

        recipe = require_iterable(changes, "changes")
        to_trigger: list[Signal] = []
        with self._col_lock:
            nxt = self._items.copy()
            for ch in recipe:
                if kind_of(ch) == ChangeKind.REMOVED:
                    item = field(ch, "item")
                    if item not in nxt:
                        raise ReactiveException("Apply cannot remove an element that is not in the set.")
                    nxt.remove(item)
            for ch in recipe:
                if kind_of(ch) == ChangeKind.ADDED:
                    item = field(ch, "item")
                    if item in nxt:
                        raise ReactiveException("Apply cannot add an element that is already in the set.")
                    nxt.add(item)
            for ch in recipe:
                if kind_of(ch) == ChangeKind.UPDATED:
                    if not nxt.replace(field(ch, "item")):
                        raise ReactiveException("Apply cannot update an element that is not in the set.")
            old = self._items
            removed = [x for x in old if x not in nxt]
            added = [x for x in nxt if x not in old]
            updated = any(old.stored(x) is not x for x in nxt if x in old)
            if not removed and not added and not updated:
                return False
            self._items = nxt
            self._value = self._picture(SetVersion(self._items))
            for x in removed + added:
                if EqKey(x) in self._item_signals:
                    to_trigger.append(self._item_signals[EqKey(x)])
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()
        return True
