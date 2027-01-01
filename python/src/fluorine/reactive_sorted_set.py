"""ReactiveSortedSet and SortedSetVersion backed by a persistent B+ tree."""

from __future__ import annotations

import threading
from collections.abc import Callable, Iterable, Iterator
from typing import Any, Generic, TypeVar

from . import block_tree as bt
from .errors import ReactiveException
from .reactive_list import ChangeKind
from .reactive_set import SetChange
from .register import Register, Signal

T = TypeVar("T")


class SortedSetVersion(Generic[T]):
    """Immutable sorted snapshot backed by a persistent B+ tree."""

    __slots__ = ("_root", "_compare", "_owner")

    def __init__(self, root: bt.Node | None, compare: Callable[[Any, Any], int]) -> None:
        object.__setattr__(self, "_owner", None)
        object.__setattr__(self, "_root", root)
        object.__setattr__(self, "_compare", compare)

    @property
    def count(self) -> int:
        return bt.count(self._root)

    def __len__(self) -> int:
        return bt.count(self._root)

    def contains(self, item: T) -> bool:
        return bt.find(self._root, item, self._compare).found

    def __contains__(self, item: object) -> bool:
        return self.contains(item)  # type: ignore[arg-type]

    def at(self, index: int) -> T:
        return bt.at_index(self._root, index)

    def __getitem__(self, index: int) -> T:
        return bt.at_index(self._root, index)

    def __iter__(self) -> Iterator[T]:
        return bt.iterate(self._root)

    def diff(self, previous: SortedSetVersion[T] | None) -> list[SetChange[T]]:
        if previous is self:
            return []
        if previous is not None and (
            not isinstance(previous, SortedSetVersion) or previous._owner is not self._owner
        ):
            raise ReactiveException("diff expects a picture from the same collection, or None")
        old_root = None if previous is None else previous._root
        changes: list[SetChange[T]] = []
        bt.diff(
            old_root,
            self._root,
            self._compare,
            on_added=lambda item: changes.append(SetChange(ChangeKind.ADDED, item)),
            on_removed=lambda item: changes.append(SetChange(ChangeKind.REMOVED, item)),
        )
        return changes

    def __repr__(self) -> str:
        return f"SortedSetVersion({list(self)!r})"



    def __setattr__(self, name: str, value: Any) -> None:
        raise AttributeError(f"{type(self).__name__} is frozen")

    def __delattr__(self, name: str) -> None:
        raise AttributeError(f"{type(self).__name__} is frozen")

class ReactiveSortedSet(Register[SortedSetVersion[T]], Generic[T]):
    """A reactive sorted set backed by a persistent B+ tree with structural sharing."""
    Version = SortedSetVersion

    def _picture(self, picture: SortedSetVersion) -> SortedSetVersion:
        object.__setattr__(picture, "_owner", self)
        return picture

    def __init__(
        self,
        items: Iterable[T] = (),
        *,
        name: str | None = None,
        compare: Callable[[T, T], int] | None = None,
    ) -> None:
        cmp_fn: Callable[[Any, Any], int] = bt.default_compare if compare is None else compare
        if not callable(cmp_fn):
            raise ReactiveException("compare must be callable")
        self._compare = cmp_fn
        root: bt.Node | None = None
        for item in items:
            root = bt.add(root, item, cmp_fn).root
        self._root: bt.Node | None = root
        self._col_lock = threading.RLock()
        self._count_signal = Signal()
        self._item_signals: list[tuple[T, Signal]] = []
        super().__init__(SortedSetVersion(self._root, cmp_fn), name=name)
        self._picture(self._value)

    @property
    def value(self) -> SortedSetVersion[T]:
        self.record_read()
        with self._col_lock:
            return self._value

    @value.setter
    def value(self, _ignored: Any) -> None:
        raise ReactiveException("ReactiveSortedSet.value is read-only")

    def _get_item_signal(self, item: T) -> Signal:
        for key, sig in self._item_signals:
            if self._compare(key, item) == 0:
                return sig
        sig = Signal()
        self._item_signals.append((item, sig))
        return sig

    def _find_item_signal(self, item: T) -> Signal | None:
        for key, sig in self._item_signals:
            if self._compare(key, item) == 0:
                return sig
        return None

    @property
    def count(self) -> int:
        self.record_read()
        with self._col_lock:
            return bt.count(self._root)

    def __len__(self) -> int:
        return self.count

    def contains(self, item: T) -> bool:
        with self._col_lock:
            sig = self._get_item_signal(item)
        sig.record_read()
        with self._col_lock:
            return bt.find(self._root, item, self._compare).found

    def __contains__(self, item: object) -> bool:
        return self.contains(item)  # type: ignore[arg-type]

    def at(self, index: int) -> T:
        if index < 0:
            raise IndexError("index out of range")
        self.record_read()
        with self._col_lock:
            return bt.at_index(self._root, index)

    def __getitem__(self, index: int) -> T:
        return self.at(index)

    def __iter__(self) -> Iterator[T]:
        return iter(self.value)

    def add(self, item: T) -> bool:
        to_trigger: list[Signal] = []
        with self._col_lock:
            res = bt.add(self._root, item, self._compare)
            if not res.changed:
                return False
            self._root = res.root
            self._value = self._picture(SortedSetVersion(self._root, self._compare))
            to_trigger.append(self._count_signal)
            sig = self._find_item_signal(item)
            if sig is not None:
                to_trigger.append(sig)
        for s in to_trigger:
            s.trigger_reactions()
        self.trigger_reactions()
        return True

    def remove(self, item: T) -> bool:
        to_trigger: list[Signal] = []
        with self._col_lock:
            res = bt.remove(self._root, item, self._compare)
            if not res.removed:
                return False
            self._root = res.root
            self._value = self._picture(SortedSetVersion(self._root, self._compare))
            to_trigger.append(self._count_signal)
            sig = self._find_item_signal(item)
            if sig is not None:
                to_trigger.append(sig)
        for s in to_trigger:
            s.trigger_reactions()
        self.trigger_reactions()
        return True

    def clear(self) -> None:
        to_trigger: list[Signal] = []
        with self._col_lock:
            if self._root is None:
                return
            old_root = self._root
            self._root = None
            self._value = self._picture(SortedSetVersion(None, self._compare))
            to_trigger.append(self._count_signal)
            for key, sig in self._item_signals:
                if bt.find(old_root, key, self._compare).found:
                    to_trigger.append(sig)
        for s in to_trigger:
            s.trigger_reactions()
        self.trigger_reactions()

    def set(self, items: Iterable[T]) -> bool:
        """Replace the contents with the distinct elements of items, keeping stored instances that remain."""
        from ._bulk import require_iterable

        incoming = require_iterable(items, "items")
        to_trigger: list[Signal] = []
        with self._col_lock:
            old_root = self._root
            new_root = None
            for item in incoming:
                found = bt.find(old_root, item, self._compare)
                chosen = found.item if found.found else item
                new_root = bt.add(new_root, chosen, self._compare).root
            old_items = list(bt.iterate(old_root))
            new_items = list(bt.iterate(new_root))
            removed = [x for x in old_items if not bt.find(new_root, x, self._compare).found]
            added = [x for x in new_items if not bt.find(old_root, x, self._compare).found]
            if not removed and not added:
                return False
            self._root = new_root
            self._value = self._picture(SortedSetVersion(new_root, self._compare))
            for x in removed + added:
                sig = self._find_item_signal(x)
                if sig is not None:
                    to_trigger.append(sig)
        for s in to_trigger:
            s.trigger_reactions()
        self.trigger_reactions()
        return True

    def apply(self, changes: Iterable[Any]) -> bool:
        """Apply changes in order as one write. A bad change raises and leaves the set unchanged."""
        from ._bulk import field, kind_of, require_iterable

        recipe = require_iterable(changes, "changes")
        to_trigger: list[Signal] = []
        with self._col_lock:
            old_root = self._root
            root = old_root
            for ch in recipe:
                kind = kind_of(ch)
                item = field(ch, "item")
                if kind == ChangeKind.REMOVED:
                    res = bt.remove(root, item, self._compare)
                    if not res.removed:
                        raise ReactiveException("Apply cannot remove an element that is not in the set.")
                    root = res.root
                elif kind == ChangeKind.ADDED:
                    res_add = bt.add(root, item, self._compare)
                    if not res_add.inserted:
                        raise ReactiveException("Apply cannot add an element that is already in the set.")
                    root = res_add.root
                elif kind == ChangeKind.UPDATED:
                    if not bt.find(root, item, self._compare).found:
                        raise ReactiveException("Apply cannot update an element that is not in the set.")
                    root = bt.add(root, item, self._compare, replace=lambda old, new: (old is not new, new)).root
                else:
                    raise ReactiveException("Apply cannot use an unrecognised change.")
            old_items = list(bt.iterate(old_root))
            new_items = list(bt.iterate(root))
            removed = [x for x in old_items if not bt.find(root, x, self._compare).found]
            added = [x for x in new_items if not bt.find(old_root, x, self._compare).found]
            updated = any(
                bt.find(root, x, self._compare).found and bt.find(root, x, self._compare).item is not x for x in old_items
            )
            if not removed and not added and not updated:
                return False
            self._root = root
            self._value = self._picture(SortedSetVersion(root, self._compare))
            for x in removed + added:
                sig = self._find_item_signal(x)
                if sig is not None:
                    to_trigger.append(sig)
        for s in to_trigger:
            s.trigger_reactions()
        self.trigger_reactions()
        return True

    def set_value(self, _new_value: Any) -> bool:
        raise TypeError("Use set(items) to replace the contents of a set.")

    def exchange(self, _new_value: Any) -> tuple[bool, Any]:
        raise TypeError("Use set(items) to replace the contents of a set.")
