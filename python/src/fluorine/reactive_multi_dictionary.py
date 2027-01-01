"""ReactiveMultiDictionary and MultiDictVersion."""

from __future__ import annotations

import threading
from collections.abc import Iterable, Iterator
from dataclasses import dataclass
from typing import Any, Generic, TypeVar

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

    __slots__ = ("_map",)

    def __init__(self, mapping: dict[K, frozenset[V]]) -> None:
        self._map: dict[K, frozenset[V]] = dict(mapping)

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
        old_map = {} if previous is None else previous._map
        new_map = self._map
        changes: list[MultiDictChange[K, V]] = []
        all_keys = set(old_map.keys()) | set(new_map.keys())
        for k in all_keys:
            old_vs = old_map.get(k, frozenset())
            new_vs = new_map.get(k, frozenset())
            for v in new_vs - old_vs:
                changes.append(MultiDictChange(ChangeKind.ADDED, k, v))
            for v in old_vs - new_vs:
                changes.append(MultiDictChange(ChangeKind.REMOVED, k, v))
        return changes

    def __repr__(self) -> str:
        return f"MultiDictVersion({ {k: set(v) for k, v in self._map.items()}!r})"


class ReactiveMultiDictionary(Register[MultiDictVersion[K, V]], Generic[K, V]):
    """A reactive multi-dictionary mapping each key to a set of distinct values."""

    def __init__(
        self,
        pairs: Iterable[tuple[K, V]] = (),
        *,
        name: str | None = None,
    ) -> None:
        self._map: dict[K, set[V]] = {}
        for k, v in pairs:
            self._map.setdefault(k, set()).add(v)
        self._col_lock = threading.RLock()
        self._count_signal = Signal()
        self._key_signals: dict[K, Signal] = {}
        self._pair_signals: dict[tuple[K, V], Signal] = {}
        super().__init__(self._snapshot(), name=name)

    def _snapshot(self) -> MultiDictVersion[K, V]:
        return MultiDictVersion({k: frozenset(vs) for k, vs in self._map.items()})

    @property
    def value(self) -> MultiDictVersion[K, V]:
        self.record_read()
        with self._col_lock:
            return self._value

    @value.setter
    def value(self, _ignored: Any) -> None:
        raise ReactiveException("ReactiveMultiDictionary.value is read-only")

    def _get_key_signal(self, key: K) -> Signal:
        sig = self._key_signals.get(key)
        if sig is None:
            sig = Signal()
            self._key_signals[key] = sig
        return sig

    def _get_pair_signal(self, key: K, value: V) -> Signal:
        pair = (key, value)
        sig = self._pair_signals.get(pair)
        if sig is None:
            sig = Signal()
            self._pair_signals[pair] = sig
        return sig

    @property
    def count(self) -> int:
        self._count_signal.record_read()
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
                vs = set()
                self._map[key] = vs
            vs.add(value)
            self._value = self._snapshot()
            if new_key:
                to_trigger.append(self._count_signal)
            if key in self._key_signals:
                to_trigger.append(self._key_signals[key])
            if (key, value) in self._pair_signals:
                to_trigger.append(self._pair_signals[(key, value)])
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
            if key in self._key_signals:
                to_trigger.append(self._key_signals[key])
            if (key, value) in self._pair_signals:
                to_trigger.append(self._pair_signals[(key, value)])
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
            if key in self._key_signals:
                to_trigger.append(self._key_signals[key])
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
                if k in self._key_signals:
                    to_trigger.append(self._key_signals[k])
                for v in vs:
                    if (k, v) in self._pair_signals:
                        to_trigger.append(self._pair_signals[(k, v)])
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()

    def __iter__(self) -> Iterator[tuple[K, V]]:
        return iter(self.value)
