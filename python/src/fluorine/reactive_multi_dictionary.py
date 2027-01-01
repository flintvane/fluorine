"""ReactiveMultiDictionary and MultiDictVersion."""

from __future__ import annotations

import threading
from collections.abc import Iterable, Iterator
from dataclasses import dataclass
from typing import Any, Generic, TypeVar

from ._keys import EqKey, EqMap, EqSet
from .errors import ReactiveException
from .reactive_list import ChangeKind
from .register import Register, Signal

K = TypeVar("K")
V = TypeVar("V")


@dataclass(frozen=True, slots=True)
class MultiDictChange(Generic[K, V]):
    kind: ChangeKind
    key: K
    value: V


class MultiDictVersion(Generic[K, V]):
    """Immutable snapshot of a ReactiveMultiDictionary."""

    __slots__ = ("_map", "_owner")

    def __init__(self, mapping: dict[K, frozenset[V]]) -> None:
        object.__setattr__(self, "_owner", None)
        object.__setattr__(self, "_map", mapping.copy() if isinstance(mapping, EqMap) else EqMap(mapping))

    @property
    def count(self) -> int:
        """Number of distinct keys."""
        return len(self._map)

    @property
    def total_count(self) -> int:
        """Total number of (key, value) pairs."""
        return sum(len(vs) for vs in self._map.values())

    def __len__(self) -> int:
        return len(self._map)

    @property
    def keys(self) -> tuple[K, ...]:
        return tuple(self._map.keys())

    def contains_key(self, key: K) -> bool:
        return key in self._map

    def contains(self, key: K, value: V) -> bool:
        vs = self._map.get(key)
        return vs is not None and value in vs

    def get_values(self, key: K) -> frozenset[V]:
        return self._map.get(key, frozenset())

    def __getitem__(self, key: K) -> frozenset[V]:
        return self.get_values(key)

    def __iter__(self) -> Iterator[tuple[K, V]]:
        for k, vs in self._map.items():
            for v in vs:
                yield (k, v)

    def diff(self, previous: MultiDictVersion[K, V] | None) -> list[MultiDictChange[K, V]]:
        if previous is self:
            return []
        if previous is not None and (
            not isinstance(previous, MultiDictVersion) or previous._owner is not self._owner
        ):
            raise ReactiveException("diff expects a picture from the same collection, or None")
        old_map = EqMap() if previous is None else previous._map
        new_map = self._map
        changes: list[MultiDictChange[K, V]] = []
        all_keys = list(new_map.keys()) + [k for k in old_map.keys() if k not in new_map]
        for k in all_keys:
            old_vs = old_map.get(k) or EqSet()
            new_vs = new_map.get(k) or EqSet()
            for v in new_vs:
                if v not in old_vs:
                    changes.append(MultiDictChange(ChangeKind.ADDED, k, v))
            for v in old_vs:
                if v not in new_vs:
                    changes.append(MultiDictChange(ChangeKind.REMOVED, k, v))
        return changes

    def __repr__(self) -> str:
        return f"MultiDictVersion({ {k: set(v) for k, v in self._map.items()}!r})"



    def __setattr__(self, name: str, value: Any) -> None:
        raise AttributeError(f"{type(self).__name__} is frozen")

    def __delattr__(self, name: str) -> None:
        raise AttributeError(f"{type(self).__name__} is frozen")

class ReactiveMultiDictionary(Register[MultiDictVersion[K, V]], Generic[K, V]):
    """A reactive multi-dictionary mapping each key to a set of distinct values."""
    Version = MultiDictVersion

    def _picture(self, picture: MultiDictVersion) -> MultiDictVersion:
        object.__setattr__(picture, "_owner", self)
        return picture

    def __init__(
        self,
        pairs: Iterable[tuple[K, V]] = (),
        *,
        name: str | None = None,
    ) -> None:
        self._map: EqMap = EqMap()
        for k, v in pairs:
            vs = self._map.get(k)
            if vs is None:
                vs = EqSet()
                self._map[k] = vs
            vs.add(v)
        self._col_lock = threading.RLock()
        self._count_signal = Signal()
        self._key_signals: dict[EqKey, Signal] = {}
        self._pair_signals: dict[tuple[EqKey, EqKey], Signal] = {}
        super().__init__(self._snapshot(), name=name)
        self._picture(self._value)

    def _snapshot(self) -> MultiDictVersion[K, V]:
        return self._picture(MultiDictVersion(EqMap([(k, vs.copy()) for k, vs in self._map.items()])))

    @property
    def value(self) -> MultiDictVersion[K, V]:
        self.record_read()
        with self._col_lock:
            return self._value

    @value.setter
    def value(self, _ignored: Any) -> None:
        raise ReactiveException("ReactiveMultiDictionary.value is read-only")

    def _get_key_signal(self, key: K) -> Signal:
        ek = EqKey(key)
        sig = self._key_signals.get(ek)
        if sig is None:
            sig = Signal()
            self._key_signals[ek] = sig
        return sig

    def _get_pair_signal(self, key: K, value: V) -> Signal:
        pair = (EqKey(key), EqKey(value))
        sig = self._pair_signals.get(pair)
        if sig is None:
            sig = Signal()
            self._pair_signals[pair] = sig
        return sig

    @property
    def count(self) -> int:
        self.record_read()
        with self._col_lock:
            return len(self._map)

    def __len__(self) -> int:
        return self.count

    def contains_key(self, key: K) -> bool:
        with self._col_lock:
            sig = self._get_key_signal(key)
        sig.record_read()
        with self._col_lock:
            return key in self._map

    def __contains__(self, key: object) -> bool:
        return self.contains_key(key)  # type: ignore[arg-type]

    def contains(self, key: K, value: V) -> bool:
        with self._col_lock:
            sig = self._get_pair_signal(key, value)
        sig.record_read()
        with self._col_lock:
            vs = self._map.get(key)
            return vs is not None and value in vs

    def get_values(self, key: K) -> frozenset[V]:
        with self._col_lock:
            sig = self._get_key_signal(key)
        sig.record_read()
        with self._col_lock:
            vs = self._map.get(key)
            return frozenset(vs) if vs is not None else frozenset()

    def __getitem__(self, key: K) -> frozenset[V]:
        return self.get_values(key)

    def add(self, key: K, value: V) -> bool:
        to_trigger: list[Signal] = []
        with self._col_lock:
            vs = self._map.get(key)
            if vs is not None and value in vs:
                return False
            new_key = vs is None
            if vs is None:
                vs = EqSet()
                self._map[key] = vs
            vs.add(value)
            self._value = self._snapshot()
            if new_key:
                to_trigger.append(self._count_signal)
            if EqKey(key) in self._key_signals:
                to_trigger.append(self._key_signals[EqKey(key)])
            if (EqKey(key), EqKey(value)) in self._pair_signals:
                to_trigger.append(self._pair_signals[(EqKey(key), EqKey(value))])
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()
        return True

    def remove(self, key: K, value: V) -> bool:
        to_trigger: list[Signal] = []
        with self._col_lock:
            vs = self._map.get(key)
            if vs is None or value not in vs:
                return False
            vs.remove(value)
            removed_key = len(vs) == 0
            if removed_key:
                del self._map[key]
            self._value = self._snapshot()
            if removed_key:
                to_trigger.append(self._count_signal)
            if EqKey(key) in self._key_signals:
                to_trigger.append(self._key_signals[EqKey(key)])
            if (EqKey(key), EqKey(value)) in self._pair_signals:
                to_trigger.append(self._pair_signals[(EqKey(key), EqKey(value))])
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()
        return True

    def remove_key(self, key: K) -> bool:
        to_trigger: list[Signal] = []
        with self._col_lock:
            vs = self._map.pop(key, None)
            if vs is None:
                return False
            self._value = self._snapshot()
            to_trigger.append(self._count_signal)
            if EqKey(key) in self._key_signals:
                to_trigger.append(self._key_signals[EqKey(key)])
            for v in vs:
                if (key, v) in self._pair_signals:
                    to_trigger.append(self._pair_signals[(key, v)])
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()
        return True

    def clear(self) -> None:
        to_trigger: list[Signal] = []
        with self._col_lock:
            if not self._map:
                return
            old = list(self._map.items())
            self._map.clear()
            self._value = self._snapshot()
            to_trigger.append(self._count_signal)
            for k, vs in old:
                if EqKey(k) in self._key_signals:
                    to_trigger.append(self._key_signals[EqKey(k)])
                for v in vs:
                    if (EqKey(k), EqKey(v)) in self._pair_signals:
                        to_trigger.append(self._pair_signals[(EqKey(k), EqKey(v))])
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()

    def __iter__(self) -> Iterator[tuple[K, V]]:
        return iter(self.value)
