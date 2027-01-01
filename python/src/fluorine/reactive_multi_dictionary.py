"""ReactiveMultiDictionary and MultiDictVersion."""

from __future__ import annotations

import threading
from collections.abc import Iterable, Iterator
from dataclasses import dataclass
from typing import Any, Generic, TypeVar

from ._keys import EqKey, EqMap, EqSet, Match, MatchMap, MatchSet2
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


def new_empty(m: Any) -> Any:
    if isinstance(m, MatchMap):
        return MatchMap(m.match, m.value_match)
    return EqMap()


def empty_values(m: Any) -> Any:
    if isinstance(m, MatchMap):
        return MatchSet2(m.value_match)
    return EqSet()



class MultiDictVersion(Generic[K, V]):
    """Immutable snapshot of a ReactiveMultiDictionary."""

    __slots__ = ("_map", "_owner")

    def __init__(self, mapping: dict[K, frozenset[V]]) -> None:
        object.__setattr__(self, "_owner", None)
        object.__setattr__(self, "_map", mapping.copy() if isinstance(mapping, (EqMap, MatchMap)) else EqMap(mapping))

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

    def get_values(self, key: K) -> tuple[V, ...]:
        vs = self._map.get(key)
        if vs is None:
            return ()
        return tuple(vs.ordered()) if isinstance(vs, MatchSet2) else tuple(vs)

    def __getitem__(self, key: K) -> tuple[V, ...]:
        return self.get_values(key)

    def __iter__(self) -> Iterator[tuple[K, V]]:
        for k, vs in self._map.items():
            for v in (vs.ordered() if isinstance(vs, MatchSet2) else vs):
                yield (k, v)

    def diff(self, previous: MultiDictVersion[K, V] | None) -> list[MultiDictChange[K, V]]:
        if previous is self:
            return []
        if previous is not None and (
            not isinstance(previous, MultiDictVersion) or previous._owner is not self._owner
        ):
            raise ReactiveException("diff expects a picture from the same collection, or None")
        old_map = new_empty(self._map) if previous is None else previous._map
        new_map = self._map
        changes: list[MultiDictChange[K, V]] = []
        all_keys = list(new_map.keys()) + [k for k in old_map.keys() if k not in new_map]
        for k in all_keys:
            old_vs = old_map.get(k) or empty_values(new_map)
            new_vs = new_map.get(k) or empty_values(new_map)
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
        key_equals: Callable[[K, K], bool] | None = None,
        value_equals: Callable[[V, V], bool] | None = None,
        key_compare: Callable[[K, K], int] | None = None,
        value_compare: Callable[[V, V], int] | None = None,
    ) -> None:
        for fn in (key_equals, value_equals, key_compare, value_compare):
            if fn is not None and not callable(fn):
                raise ReactiveException("equality and compare options must be callable")
        self._key_match = Match(key_equals, key_compare)
        self._value_match = Match(value_equals, value_compare)
        self._map: Any = MatchMap(self._key_match, self._value_match)
        for k, v in pairs:
            vs = self._map.get(k)
            if vs is None:
                vs = MatchSet2(self._value_match)
                self._map[k] = vs
            vs.add(v)
        self._col_lock = threading.RLock()
        self._count_signal = Signal()
        self._key_signals: Any = {} if not self._key_match.custom else []
        self._presence_signals: Any = {} if not self._key_match.custom else []
        self._pair_signals: Any = {} if not (self._key_match.custom or self._value_match.custom) else []
        super().__init__(self._snapshot(), name=name)
        self._picture(self._value)
        self._empty_picture = self._value if len(self._map) == 0 else None

    def _snapshot(self) -> MultiDictVersion[K, V]:
        if len(self._map) == 0 and getattr(self, "_empty_picture", None) is not None:
            return self._empty_picture
        picture = self._picture(MultiDictVersion(self._map.copy()))
        if len(self._map) == 0:
            self._empty_picture = picture
        return picture

    @property
    def value(self) -> MultiDictVersion[K, V]:
        self.record_read()
        with self._col_lock:
            return self._value

    @value.setter
    def value(self, _ignored: Any) -> None:
        raise ReactiveException("ReactiveMultiDictionary.value is read-only")

    def _lookup(self, table: Any, key: Any, match: Match) -> Signal | None:
        if isinstance(table, dict):
            return table.get(key)
        for sample, sig in table:
            if match.same(key, sample):
                return sig
        return None

    def _store(self, table: Any, key: Any, sig: Signal) -> None:
        if isinstance(table, dict):
            table[key] = sig
        else:
            table.append((key, sig))

    def _kkey(self, key: K) -> Any:
        return EqKey(key) if isinstance(self._key_signals, dict) else key

    def _pkey(self, key: K) -> Any:
        return EqKey(key) if isinstance(self._presence_signals, dict) else key

    def _pairkey(self, key: K, value: V) -> Any:
        return (EqKey(key), EqKey(value)) if isinstance(self._pair_signals, dict) else (key, value)

    def _pair_lookup(self, pair: Any) -> Signal | None:
        if isinstance(self._pair_signals, dict):
            return self._pair_signals.get(pair)
        for (k, v), sig in self._pair_signals:
            if self._key_match.same(pair[0], k) and self._value_match.same(pair[1], v):
                return sig
        return None

    def _get_key_signal(self, key: K) -> Signal:
        ek = self._kkey(key)
        sig = self._lookup(self._key_signals, ek, self._key_match)
        if sig is None:
            sig = Signal()
            self._store(self._key_signals, key if not isinstance(self._key_signals, dict) else ek, sig)
        return sig

    def _get_pair_signal(self, key: K, value: V) -> Signal:
        pair = self._pairkey(key, value)
        sig = self._pair_lookup(pair)
        if sig is None:
            sig = Signal()
            self._store(self._pair_signals, pair, sig)
        return sig

    @property
    def count(self) -> int:
        self.record_read()
        with self._col_lock:
            return len(self._map)

    def __len__(self) -> int:
        return self.count

    def _get_presence_signal(self, key: K) -> Signal:
        ek = self._pkey(key)
        sig = self._lookup(self._presence_signals, ek, self._key_match)
        if sig is None:
            sig = Signal()
            self._store(self._presence_signals, key if not isinstance(self._presence_signals, dict) else ek, sig)
        return sig

    def _presence_changed(self, key: K, to_trigger: list[Signal]) -> None:
        sig = self._lookup(self._presence_signals, self._pkey(key), self._key_match)
        if sig is not None:
            to_trigger.append(sig)

    def contains_key(self, key: K) -> bool:
        with self._col_lock:
            sig = self._get_presence_signal(key)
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

    def get_values(self, key: K) -> tuple[V, ...]:
        with self._col_lock:
            sig = self._get_key_signal(key)
        sig.record_read()
        with self._col_lock:
            vs = self._map.get(key)
            return tuple(vs.ordered()) if vs is not None else ()

    def __getitem__(self, key: K) -> tuple[V, ...]:
        return self.get_values(key)

    def add(self, key: K, value: V) -> bool:
        to_trigger: list[Signal] = []
        with self._col_lock:
            vs = self._map.get(key)
            if vs is not None and value in vs:
                return False
            new_key = vs is None
            if vs is None:
                vs = MatchSet2(self._value_match)
                self._map[key] = vs
            vs.add(value)
            self._value = self._snapshot()
            if new_key:
                to_trigger.append(self._count_signal)
                self._presence_changed(key, to_trigger)
            sig_ = self._lookup(self._key_signals, self._kkey(key), self._key_match)
            if sig_ is not None:
                to_trigger.append(sig_)
            sig_ = self._pair_lookup(self._pairkey(key, value))
            if sig_ is not None:
                to_trigger.append(sig_)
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
                self._presence_changed(key, to_trigger)
            sig_ = self._lookup(self._key_signals, self._kkey(key), self._key_match)
            if sig_ is not None:
                to_trigger.append(sig_)
            sig_ = self._pair_lookup(self._pairkey(key, value))
            if sig_ is not None:
                to_trigger.append(sig_)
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
            self._presence_changed(key, to_trigger)
            sig_ = self._lookup(self._key_signals, self._kkey(key), self._key_match)
            if sig_ is not None:
                to_trigger.append(sig_)
            for v in vs:
                sig_ = self._pair_lookup(self._pairkey(key, v))
                if sig_ is not None:
                    to_trigger.append(sig_)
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
                self._presence_changed(k, to_trigger)
                sig_ = self._lookup(self._key_signals, self._kkey(k), self._key_match)
                if sig_ is not None:
                    to_trigger.append(sig_)
                for v in vs:
                    sig_ = self._pair_lookup(self._pairkey(k, v))
                    if sig_ is not None:
                        to_trigger.append(sig_)
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()

    def __iter__(self) -> Iterator[tuple[K, V]]:
        return iter(self.value)


    def _replace_map(self, nxt: EqMap) -> bool:
        """Publish nxt if it differs from the current map, notifying affected keys and pairs."""
        to_trigger: list[Signal] = []
        old = self._map
        touched_keys: list[K] = []
        touched_pairs: list[tuple[K, V]] = []
        for k, vs in nxt.items():
            prev = old.get(k)
            if prev is None:
                touched_keys.append(k)
                touched_pairs.extend((k, v) for v in vs)
            else:
                changed = False
                for v in vs:
                    if v not in prev:
                        touched_pairs.append((k, v))
                        changed = True
                for v in prev:
                    if v not in vs:
                        touched_pairs.append((k, v))
                        changed = True
                if changed:
                    touched_keys.append(k)
        for k in old.keys():
            if k not in nxt:
                touched_keys.append(k)
                touched_pairs.extend((k, v) for v in old[k])
        if not touched_keys and not touched_pairs:
            return False
        self._map = nxt
        self._value = self._snapshot()
        for k in touched_keys:
            if (k in old) != (k in nxt):
                self._presence_changed(k, to_trigger)
            sig_ = self._lookup(self._key_signals, self._kkey(k), self._key_match)
            if sig_ is not None:
                to_trigger.append(sig_)
        for k, v in touched_pairs:
            sig_ = self._pair_lookup(self._pairkey(k, v))
            if sig_ is not None:
                to_trigger.append(sig_)
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()
        return True

    def set(self, pairs: Iterable[tuple[K, V]]) -> bool:
        """Make the pairs equal to pairs in one write."""
        from ._bulk import require_iterable

        incoming = require_iterable(pairs, "pairs")
        with self._col_lock:
            nxt = MatchMap(self._key_match, self._value_match)
            for k, v in incoming:
                vs = nxt.get(k)
                if vs is None:
                    vs = MatchSet2(self._value_match)
                    nxt[k] = vs
                vs.add(v)
            return self._replace_map(nxt)

    def apply(self, changes: Iterable[Any]) -> bool:
        """Apply removed, then added pairs as one write. An updated change raises."""
        from ._bulk import field, kind_of, require_iterable

        recipe = require_iterable(changes, "changes")
        with self._col_lock:
            nxt = self._map.copy()
            for ch in recipe:
                kind = kind_of(ch)
                if kind == ChangeKind.UPDATED:
                    raise ReactiveException("Apply cannot update a pair in a multi-dictionary.")
            for ch in recipe:
                if kind_of(ch) != ChangeKind.REMOVED:
                    continue
                k, v = field(ch, "key"), field(ch, "value")
                vs = nxt.get(k)
                if vs is None or v not in vs:
                    raise ReactiveException("Apply cannot remove a pair that is not in the multi-dictionary.")
                vs.remove(v)
                if len(vs) == 0:
                    del nxt[k]
            for ch in recipe:
                if kind_of(ch) != ChangeKind.ADDED:
                    continue
                k, v = field(ch, "key"), field(ch, "value")
                vs = nxt.get(k)
                if vs is not None and v in vs:
                    raise ReactiveException("Apply cannot add a pair that is already in the multi-dictionary.")
                if vs is None:
                    vs = MatchSet2(self._value_match)
                    nxt[k] = vs
                vs.add(v)
            return self._replace_map(nxt)

    def set_value(self, _new_value: Any) -> bool:
        raise TypeError("Use set(pairs) to replace the pairs of a multi-dictionary.")

    def exchange(self, _new_value: Any) -> tuple[bool, Any]:
        raise TypeError("Use set(pairs) to replace the pairs of a multi-dictionary.")
