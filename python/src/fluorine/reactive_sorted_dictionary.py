"""ReactiveSortedDictionary and SortedDictionaryVersion backed by a persistent B+ tree."""

from __future__ import annotations

import threading
from collections.abc import Callable, Iterable, Iterator, Mapping
from typing import Any, Generic, TypeVar

from . import block_tree as bt
from .errors import ReactiveException
from .reactive_dictionary import DictChange
from .reactive_list import ChangeKind
from .register import Register, Signal, default_equals

K = TypeVar("K")
V = TypeVar("V")


class SortedDictionaryVersion(Generic[K, V]):
    """Immutable sorted dictionary snapshot backed by a persistent B+ tree."""

    __slots__ = ("_root", "_key_compare", "_entry_compare", "_value_equals", "_owner")

    def __init__(
        self,
        root: bt.Node | None,
        key_compare: Callable[[Any, Any], int],
        entry_compare: Callable[[Any, Any], int],
        value_equals: Callable[[Any, Any], bool],
    ) -> None:
        object.__setattr__(self, "_owner", None)
        object.__setattr__(self, "_root", root)
        object.__setattr__(self, "_key_compare", key_compare)
        object.__setattr__(self, "_entry_compare", entry_compare)
        object.__setattr__(self, "_value_equals", value_equals)

    @property
    def count(self) -> int:
        return bt.count(self._root)

    def __len__(self) -> int:
        return bt.count(self._root)

    @property
    def keys(self) -> tuple[K, ...]:
        return tuple(k for k, _ in bt.iterate(self._root))

    @property
    def values(self) -> tuple[V, ...]:
        return tuple(v for _, v in bt.iterate(self._root))

    def items(self) -> tuple[tuple[K, V], ...]:
        return tuple(bt.iterate(self._root))

    def contains_key(self, key: K) -> bool:
        return bt.find(self._root, (key, None), self._entry_compare).found

    def __contains__(self, key: object) -> bool:
        return self.contains_key(key)  # type: ignore[arg-type]

    def __getitem__(self, key: K) -> V:
        res = bt.find(self._root, (key, None), self._entry_compare)
        if not res.found:
            raise KeyError(key)
        return res.item[1]

    def get(self, key: K, default: Any = None) -> Any:
        res = bt.find(self._root, (key, None), self._entry_compare)
        return res.item[1] if res.found else default

    def try_get_value(self, key: K) -> tuple[bool, V | None]:
        res = bt.find(self._root, (key, None), self._entry_compare)
        return (True, res.item[1]) if res.found else (False, None)

    def __iter__(self) -> Iterator[tuple[K, V]]:
        return bt.iterate(self._root)

    def diff(self, previous: SortedDictionaryVersion[K, V] | None) -> list[DictChange[K, V]]:
        if previous is self:
            return []
        if previous is not None and (
            not isinstance(previous, SortedDictionaryVersion) or previous._owner is not self._owner
        ):
            raise ReactiveException("diff expects a picture from the same collection, or None")
        old_root = None if previous is None else previous._root
        changes: list[DictChange[K, V]] = []

        def _on_matched(old_e: tuple[K, V], new_e: tuple[K, V]) -> None:
            if not self._value_equals(old_e[1], new_e[1]):
                changes.append(DictChange(ChangeKind.UPDATED, new_e[0], new_e[1], old_e[1]))

        bt.diff(
            old_root,
            self._root,
            self._entry_compare,
            on_added=lambda e: changes.append(DictChange(ChangeKind.ADDED, e[0], e[1], None)),
            on_removed=lambda e: changes.append(DictChange(ChangeKind.REMOVED, e[0], None, e[1])),
            on_matched=_on_matched,
        )
        return changes

    def __repr__(self) -> str:
        return f"SortedDictionaryVersion({dict(self)!r})"



    def __setattr__(self, name: str, value: Any) -> None:
        raise AttributeError(f"{type(self).__name__} is frozen")

    def __delattr__(self, name: str) -> None:
        raise AttributeError(f"{type(self).__name__} is frozen")

class ReactiveSortedDictionary(Register[SortedDictionaryVersion[K, V]], Generic[K, V]):
    """A reactive sorted dictionary backed by a persistent B+ tree."""
    Version = SortedDictionaryVersion

    def _picture(self, picture: SortedDictionaryVersion) -> SortedDictionaryVersion:
        object.__setattr__(picture, "_owner", self)
        return picture

    def __init__(
        self,
        entries: Mapping[K, V] | Iterable[tuple[K, V]] = (),
        *,
        name: str | None = None,
        compare: Callable[[K, K], int] | None = None,
        value_equals: Callable[[V, V], bool] | None = None,
    ) -> None:
        kcmp: Callable[[Any, Any], int] = bt.default_compare if compare is None else compare
        veq: Callable[[Any, Any], bool] = default_equals if value_equals is None else value_equals
        if not callable(kcmp):
            raise ReactiveException("compare must be callable")
        if not callable(veq):
            raise ReactiveException("value_equals must be callable")
        self._key_compare = kcmp
        self._entry_compare = lambda a, b: kcmp(a[0], b[0])
        self._value_equals = veq
        root: bt.Node | None = None
        items = entries.items() if isinstance(entries, Mapping) else entries
        for k, v in items:
            root = bt.add(
                root,
                (k, v),
                self._entry_compare,
                replace=lambda old, new: (not veq(old[1], new[1]), (old[0], new[1])),
            ).root
        self._root: bt.Node | None = root
        self._col_lock = threading.RLock()
        self._count_signal = Signal()
        self._key_signals: list[tuple[K, Signal]] = []
        self._presence_signals: list[tuple[K, Signal]] = []
        super().__init__(
            SortedDictionaryVersion(self._root, kcmp, self._entry_compare, veq),
            name=name,
        )
        self._picture(self._value)

    @property
    def value(self) -> SortedDictionaryVersion[K, V]:
        self.record_read()
        with self._col_lock:
            return self._value

    @value.setter
    def value(self, _ignored: Any) -> None:
        raise ReactiveException("ReactiveSortedDictionary.value is read-only")

    def _get_key_signal(self, key: K) -> Signal:
        for k, sig in self._key_signals:
            if self._key_compare(k, key) == 0:
                return sig
        sig = Signal()
        self._key_signals.append((key, sig))
        return sig

    def _find_key_signal(self, key: K) -> Signal | None:
        for k, sig in self._key_signals:
            if self._key_compare(k, key) == 0:
                return sig
        return None

    def _get_presence_signal(self, key: K) -> Signal:
        """Signal for readers of whether key is present."""
        for k, sig in self._presence_signals:
            if self._key_compare(k, key) == 0:
                return sig
        sig = Signal()
        self._presence_signals.append((key, sig))
        return sig

    def _find_presence_signal(self, key: K) -> Signal | None:
        for k, sig in self._presence_signals:
            if self._key_compare(k, key) == 0:
                return sig
        return None

    @property
    def count(self) -> int:
        self.record_read()
        with self._col_lock:
            return bt.count(self._root)

    def __len__(self) -> int:
        return self.count

    def contains_key(self, key: K) -> bool:
        with self._col_lock:
            sig = self._get_presence_signal(key)
        sig.record_read()
        with self._col_lock:
            return bt.find(self._root, (key, None), self._entry_compare).found

    def __contains__(self, key: object) -> bool:
        return self.contains_key(key)  # type: ignore[arg-type]

    def __getitem__(self, key: K) -> V:
        with self._col_lock:
            sig = self._get_key_signal(key)
        sig.record_read()
        with self._col_lock:
            res = bt.find(self._root, (key, None), self._entry_compare)
            if not res.found:
                raise KeyError(key)
            return res.item[1]

    def get(self, key: K, default: Any = None) -> Any:
        with self._col_lock:
            sig = self._get_key_signal(key)
        sig.record_read()
        with self._col_lock:
            res = bt.find(self._root, (key, None), self._entry_compare)
            return res.item[1] if res.found else default

    def try_get_value(self, key: K) -> tuple[bool, V | None]:
        with self._col_lock:
            sig = self._get_key_signal(key)
        sig.record_read()
        with self._col_lock:
            res = bt.find(self._root, (key, None), self._entry_compare)
            return (True, res.item[1]) if res.found else (False, None)

    def __setitem__(self, key: K, val: V) -> None:
        self.set(key, val)

    def set(self, key: K, val: V) -> bool:
        to_trigger: list[Signal] = []
        with self._col_lock:
            res = bt.add(
                self._root,
                (key, val),
                self._entry_compare,
                replace=lambda old, new: (not self._value_equals(old[1], new[1]), (old[0], new[1])),
            )
            if not res.changed:
                return False
            self._root = res.root
            self._value = self._picture(SortedDictionaryVersion(
                self._root, self._key_compare, self._entry_compare, self._value_equals
            ))
            if res.inserted:
                to_trigger.append(self._count_signal)
                psig = self._find_presence_signal(key)
                if psig is not None:
                    to_trigger.append(psig)
            sig = self._find_key_signal(key)
            if sig is not None:
                to_trigger.append(sig)
        for s in to_trigger:
            s.trigger_reactions()
        self.trigger_reactions()
        return True

    def remove(self, key: K) -> bool:
        to_trigger: list[Signal] = []
        with self._col_lock:
            res = bt.remove(self._root, (key, None), self._entry_compare)
            if not res.removed:
                return False
            self._root = res.root
            self._value = self._picture(SortedDictionaryVersion(
                self._root, self._key_compare, self._entry_compare, self._value_equals
            ))
            to_trigger.append(self._count_signal)
            psig = self._find_presence_signal(key)
            if psig is not None:
                to_trigger.append(psig)
            sig = self._find_key_signal(key)
            if sig is not None:
                to_trigger.append(sig)
        for s in to_trigger:
            s.trigger_reactions()
        self.trigger_reactions()
        return True

    def __delitem__(self, key: K) -> None:
        if not self.remove(key):
            raise KeyError(key)

    def clear(self) -> None:
        to_trigger: list[Signal] = []
        with self._col_lock:
            if self._root is None:
                return
            old_root = self._root
            self._root = None
            self._value = self._picture(SortedDictionaryVersion(
                None, self._key_compare, self._entry_compare, self._value_equals
            ))
            to_trigger.append(self._count_signal)
            for k, sig in self._presence_signals:
                if bt.find(old_root, (k, None), self._entry_compare).found:
                    to_trigger.append(sig)
            for k, sig in self._key_signals:
                if bt.find(old_root, (k, None), self._entry_compare).found:
                    to_trigger.append(sig)
        for s in to_trigger:
            s.trigger_reactions()
        self.trigger_reactions()

    def keys(self) -> tuple[K, ...]:
        return self.value.keys

    def values(self) -> tuple[V, ...]:
        return self.value.values

    def items(self) -> tuple[tuple[K, V], ...]:
        return self.value.items()

    def __iter__(self) -> Iterator[K]:
        return iter(self.value.keys)

    def apply(self, changes: Iterable[Any]) -> bool:
        """Apply removed, then added, then updated changes as one write."""
        from ._bulk import field, kind_of, require_iterable

        recipe = require_iterable(changes, "changes")
        to_trigger: list[Signal] = []
        with self._col_lock:
            old_root = self._root
            root = old_root
            for ch in recipe:
                if kind_of(ch) != ChangeKind.REMOVED:
                    continue
                key = field(ch, "key")
                res = bt.remove(root, (key, None), self._entry_compare)
                if not res.removed:
                    raise ReactiveException("Apply cannot remove a key that is not in the dictionary.")
                root = res.root
            for ch in recipe:
                if kind_of(ch) != ChangeKind.ADDED:
                    continue
                key = field(ch, "key")
                if bt.find(root, (key, None), self._entry_compare).found:
                    raise ReactiveException("Apply cannot add a key that is already in the dictionary.")
                root = bt.add(root, (key, field(ch, "value")), self._entry_compare).root
            for ch in recipe:
                if kind_of(ch) != ChangeKind.UPDATED:
                    continue
                key = field(ch, "key")
                if not bt.find(root, (key, None), self._entry_compare).found:
                    raise ReactiveException("Apply cannot update a key that is not in the dictionary.")
                root = bt.add(root, (key, field(ch, "value")), self._entry_compare, replace=lambda old, new: (not self._value_equals(old[1], new[1]), (old[0], new[1]))).root
            old_items = list(bt.iterate(old_root))
            new_items = list(bt.iterate(root))
            old_keys = [e[0] for e in old_items]
            new_keys = [e[0] for e in new_items]
            touched = []
            for e in new_items:
                prev = bt.find(old_root, (e[0], None), self._entry_compare)
                if not prev.found or not self._value_equals(prev.item[1], e[1]):
                    touched.append(e[0])
            for e in old_items:
                if not bt.find(root, (e[0], None), self._entry_compare).found:
                    touched.append(e[0])
            if not touched and root is old_root:
                return False
            if not touched:
                return False
            self._root = root
            self._value = self._picture(SortedDictionaryVersion(root, self._key_compare, self._entry_compare, self._value_equals))
            for k in old_keys:
                if not bt.find(root, (k, None), self._entry_compare).found:
                    psig = self._find_presence_signal(k)
                    if psig is not None:
                        to_trigger.append(psig)
            for k in new_keys:
                if not bt.find(old_root, (k, None), self._entry_compare).found:
                    psig = self._find_presence_signal(k)
                    if psig is not None:
                        to_trigger.append(psig)
            for k in touched:
                sig = self._find_key_signal(k)
                if sig is not None:
                    to_trigger.append(sig)
        for s in to_trigger:
            s.trigger_reactions()
        self.trigger_reactions()
        return True

    def set_value(self, _new_value: Any) -> bool:
        raise TypeError("Use set(key, value) to write a dictionary entry.")

    def exchange(self, _new_value: Any) -> tuple[bool, Any]:
        raise TypeError("Use set(key, value) to write a dictionary entry.")
