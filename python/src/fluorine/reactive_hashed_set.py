"""ReactiveHashedSet and HashedSetVersion backed by a persistent 32-way HAMT."""

from __future__ import annotations

import threading
from collections.abc import Callable, Iterable, Iterator
from typing import Any, Generic, TypeVar

from . import hash_trie as ht
from .errors import ReactiveException
from .reactive_list import ChangeKind
from .reactive_set import SetChange
from .register import Register, Signal, default_equals

T = TypeVar("T")
_IDENTITY = lambda x: x


class HashedSetVersion(Generic[T]):
    """Immutable snapshot of a ReactiveHashedSet backed by a persistent 32-way HAMT."""

    __slots__ = ("_root", "_hash_fn", "_equals", "_owner")

    def __init__(
        self,
        root: ht.Node | None,
        hash_fn: Callable[[Any], int],
        equals: Callable[[Any, Any], bool],
    ) -> None:
        object.__setattr__(self, "_owner", None)
        object.__setattr__(self, "_root", root)
        object.__setattr__(self, "_hash_fn", hash_fn)
        object.__setattr__(self, "_equals", equals)

    @property
    def count(self) -> int:
        return ht.count(self._root)

    def __len__(self) -> int:
        return ht.count(self._root)

    def contains(self, item: T) -> bool:
        return ht.find(self._root, self._hash_fn(item) & 0xFFFFFFFF, item, _IDENTITY, self._equals).found

    def __contains__(self, item: object) -> bool:
        return self.contains(item)  # type: ignore[arg-type]

    def __iter__(self) -> Iterator[T]:
        return ht.iterate(self._root)

    def diff(self, previous: HashedSetVersion[T] | None) -> list[SetChange[T]]:
        if previous is self:
            return []
        if previous is not None and (
            not isinstance(previous, HashedSetVersion) or previous._owner is not self._owner
        ):
            raise ReactiveException("diff expects a picture from the same collection, or None")
        old_root = None if previous is None else previous._root
        changes: list[SetChange[T]] = []
        ht.diff(
            old_root,
            self._root,
            _IDENTITY,
            self._equals,
            on_added=lambda item: changes.append(SetChange(ChangeKind.ADDED, item)),
            on_removed=lambda item: changes.append(SetChange(ChangeKind.REMOVED, item)),
        )
        return changes

    def __repr__(self) -> str:
        return f"HashedSetVersion({list(self)!r})"



    def __setattr__(self, name: str, value: Any) -> None:
        raise AttributeError(f"{type(self).__name__} is frozen")

    def __delattr__(self, name: str) -> None:
        raise AttributeError(f"{type(self).__name__} is frozen")

class ReactiveHashedSet(Register[HashedSetVersion[T]], Generic[T]):
    """A reactive hashed set backed by a persistent 32-way HAMT with structural sharing."""
    Version = HashedSetVersion

    def _picture(self, picture: HashedSetVersion) -> HashedSetVersion:
        object.__setattr__(picture, "_owner", self)
        return picture

    def __init__(
        self,
        items: Iterable[T] = (),
        *,
        name: str | None = None,
        hash_fn: Callable[[T], int] | None = None,
        equals: Callable[[T, T], bool] | None = None,
    ) -> None:
        hfn: Callable[[Any], int] = ht.default_hash if hash_fn is None else hash_fn
        eq: Callable[[Any, Any], bool] = default_equals if equals is None else equals
        if not callable(hfn):
            raise ReactiveException("hash_fn must be callable")
        if not callable(eq):
            raise ReactiveException("equals must be callable")
        self._hash_fn = hfn
        self._item_equals = eq
        root: ht.Node | None = None
        for item in items:
            root = ht.add(root, hfn(item) & 0xFFFFFFFF, item, _IDENTITY, eq).root
        self._root: ht.Node | None = root
        self._col_lock = threading.RLock()
        self._count_signal = Signal()
        self._item_signals: list[tuple[T, Signal]] = []
        super().__init__(HashedSetVersion(self._root, hfn, eq), name=name)
        self._picture(self._value)

    @property
    def value(self) -> HashedSetVersion[T]:
        self.record_read()
        with self._col_lock:
            return self._value

    @value.setter
    def value(self, _ignored: Any) -> None:
        raise ReactiveException("ReactiveHashedSet.value is read-only")

    def _get_item_signal(self, item: T) -> Signal:
        for k, sig in self._item_signals:
            if self._item_equals(k, item):
                return sig
        sig = Signal()
        self._item_signals.append((item, sig))
        return sig

    def _find_item_signal(self, item: T) -> Signal | None:
        for k, sig in self._item_signals:
            if self._item_equals(k, item):
                return sig
        return None

    @property
    def count(self) -> int:
        self.record_read()
        with self._col_lock:
            return ht.count(self._root)

    def __len__(self) -> int:
        return self.count

    def contains(self, item: T) -> bool:
        with self._col_lock:
            sig = self._get_item_signal(item)
        sig.record_read()
        with self._col_lock:
            return ht.find(
                self._root, self._hash_fn(item) & 0xFFFFFFFF, item, _IDENTITY, self._item_equals
            ).found

    def __contains__(self, item: object) -> bool:
        return self.contains(item)  # type: ignore[arg-type]

    def __iter__(self) -> Iterator[T]:
        return iter(self.value)

    def add(self, item: T) -> bool:
        to_trigger: list[Signal] = []
        with self._col_lock:
            res = ht.add(self._root, self._hash_fn(item) & 0xFFFFFFFF, item, _IDENTITY, self._item_equals)
            if not res.changed:
                return False
            self._root = res.root
            self._value = self._picture(HashedSetVersion(self._root, self._hash_fn, self._item_equals))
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
            res = ht.remove(self._root, self._hash_fn(item) & 0xFFFFFFFF, item, _IDENTITY, self._item_equals)
            if not res.removed:
                return False
            self._root = res.root
            self._value = self._picture(HashedSetVersion(self._root, self._hash_fn, self._item_equals))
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
            self._value = self._picture(HashedSetVersion(None, self._hash_fn, self._item_equals))
            to_trigger.append(self._count_signal)
            for k, sig in self._item_signals:
                if ht.find(old_root, self._hash_fn(k) & 0xFFFFFFFF, k, _IDENTITY, self._item_equals).found:
                    to_trigger.append(sig)
        for s in to_trigger:
            s.trigger_reactions()
        self.trigger_reactions()
