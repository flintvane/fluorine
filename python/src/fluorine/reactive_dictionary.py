"""ReactiveDictionary and DictionaryVersion."""

from __future__ import annotations

import threading
from collections.abc import Callable, Iterable, Iterator, Mapping
from dataclasses import dataclass
from typing import Any, Generic, TypeVar

from ._keys import EqKey, EqMap
from .errors import ReactiveException
from .reactive_list import ChangeKind
from .register import Register, Signal, default_equals

K = TypeVar("K")
V = TypeVar("V")
_MISSING = object()


@dataclass(frozen=True, slots=True)
class DictChange(Generic[K, V]):
    kind: ChangeKind
    key: K
    value: V | None = None
    old_value: V | None = None


class DictionaryVersion(Generic[K, V]):
    """Immutable snapshot of a ReactiveDictionary. Reading it records nothing."""

    __slots__ = ("_entries", "_value_equals", "_owner")

    def __init__(
        self,
        entries: dict[K, V],
        value_equals: Callable[[V, V], bool] = default_equals,
    ) -> None:
        object.__setattr__(self, "_owner", None)
        object.__setattr__(self, "_entries", entries.copy() if isinstance(entries, EqMap) else EqMap(entries))
        object.__setattr__(self, "_value_equals", value_equals)

    @property
    def count(self) -> int:
        return len(self._entries)

    def __len__(self) -> int:
        return len(self._entries)

    @property
    def keys(self) -> tuple[K, ...]:
        return tuple(self._entries.keys())

    @property
    def values(self) -> tuple[V, ...]:
        return tuple(self._entries.values())

    def items(self) -> tuple[tuple[K, V], ...]:
        return tuple(self._entries.items())

    def contains_key(self, key: K) -> bool:
        return key in self._entries

    def __contains__(self, key: object) -> bool:
        return key in self._entries

    def __getitem__(self, key: K) -> V:
        return self._entries[key]

    def get(self, key: K, default: Any = None) -> Any:
        return self._entries.get(key, default)

    def try_get_value(self, key: K) -> tuple[bool, V | None]:
        val = self._entries.get(key, _MISSING)
        if val is _MISSING:
            return (False, None)
        return (True, val)  # type: ignore[return-value]

    def __iter__(self) -> Iterator[tuple[K, V]]:
        return iter(self._entries.items())

    def diff(self, previous: DictionaryVersion[K, V] | None) -> list[DictChange[K, V]]:
        if previous is self:
            return []
        if previous is not None and (
            not isinstance(previous, DictionaryVersion) or previous._owner is not self._owner
        ):
            raise ReactiveException("diff expects a picture from the same collection, or None")
        old_map = {} if previous is None else previous._entries
        new_map = self._entries
        changes: list[DictChange[K, V]] = []
        for k, v in new_map.items():
            if k not in old_map:
                changes.append(DictChange(ChangeKind.ADDED, k, v, None))
            elif not self._value_equals(old_map[k], v):
                changes.append(DictChange(ChangeKind.UPDATED, k, v, old_map[k]))
        for k, old_v in old_map.items():
            if k not in new_map:
                changes.append(DictChange(ChangeKind.REMOVED, k, None, old_v))
        return changes

    def __repr__(self) -> str:
        return f"DictionaryVersion({self._entries.plain()!r})"



    def __setattr__(self, name: str, value: Any) -> None:
        raise AttributeError(f"{type(self).__name__} is frozen")

    def __delattr__(self, name: str) -> None:
        raise AttributeError(f"{type(self).__name__} is frozen")

class ReactiveDictionary(Register[DictionaryVersion[K, V]], Generic[K, V]):
    """A reactive dictionary with per-key and count subscriptions."""
    Version = DictionaryVersion

    def _picture(self, picture: DictionaryVersion) -> DictionaryVersion:
        object.__setattr__(picture, "_owner", self)
        return picture

    def __init__(
        self,
        entries: Mapping[K, V] | Iterable[tuple[K, V]] = (),
        *,
        name: str | None = None,
        value_equals: Callable[[V, V], bool] | None = None,
    ) -> None:
        veq = default_equals if value_equals is None else value_equals
        if not callable(veq):
            raise ReactiveException("value_equals must be callable")
        self._value_equals: Callable[[Any, Any], bool] = veq
        self._entries: EqMap = EqMap(dict(entries) if isinstance(entries, Mapping) else dict(entries))
        self._col_lock = threading.RLock()
        self._count_signal = Signal()
        self._key_signals: dict[EqKey, Signal] = {}
        self._presence_signals: dict[EqKey, Signal] = {}
        super().__init__(DictionaryVersion(self._entries, veq), name=name)
        self._picture(self._value)

    @property
    def value(self) -> DictionaryVersion[K, V]:
        self.record_read()
        with self._col_lock:
            return self._value

    @value.setter
    def value(self, _ignored: Any) -> None:
        raise ReactiveException("ReactiveDictionary.value is read-only")

    def _get_key_signal(self, key: K) -> Signal:
        """Signal for readers of the value stored under key."""
        ek = EqKey(key)
        sig = self._key_signals.get(ek)
        if sig is None:
            sig = Signal()
            self._key_signals[ek] = sig
        return sig

    def _get_presence_signal(self, key: K) -> Signal:
        """Signal for readers of whether key is present."""
        ek = EqKey(key)
        sig = self._presence_signals.get(ek)
        if sig is None:
            sig = Signal()
            self._presence_signals[ek] = sig
        return sig

    def _fire_key(self, key: K, presence: bool, to_trigger: list[Signal]) -> None:
        ek = EqKey(key)
        if presence and ek in self._presence_signals:
            to_trigger.append(self._presence_signals[ek])
        if ek in self._key_signals:
            to_trigger.append(self._key_signals[ek])

    @property
    def count(self) -> int:
        self.record_read()
        with self._col_lock:
            return len(self._entries)

    def __len__(self) -> int:
        return self.count

    def contains_key(self, key: K) -> bool:
        with self._col_lock:
            sig = self._get_presence_signal(key)
        sig.record_read()
        with self._col_lock:
            return key in self._entries

    def __contains__(self, key: object) -> bool:
        return self.contains_key(key)  # type: ignore[arg-type]

    def __getitem__(self, key: K) -> V:
        with self._col_lock:
            sig = self._get_key_signal(key)
        sig.record_read()
        with self._col_lock:
            if key not in self._entries:
                raise KeyError(key)
            return self._entries[key]

    def get(self, key: K, default: Any = None) -> Any:
        with self._col_lock:
            sig = self._get_key_signal(key)
        sig.record_read()
        with self._col_lock:
            return self._entries.get(key, default)

    def try_get_value(self, key: K) -> tuple[bool, V | None]:
        with self._col_lock:
            sig = self._get_key_signal(key)
        sig.record_read()
        with self._col_lock:
            val = self._entries.get(key, _MISSING)
            if val is _MISSING:
                return (False, None)
            return (True, val)  # type: ignore[return-value]

    def __setitem__(self, key: K, val: V) -> None:
        self.set(key, val)

    def set(self, key: K, val: V) -> bool:
        to_trigger: list[Signal] = []
        with self._col_lock:
            existed = key in self._entries
            if existed and self._value_equals(self._entries[key], val):
                return False
            self._entries[key] = val
            self._value = self._picture(DictionaryVersion(self._entries, self._value_equals))
            if not existed:
                to_trigger.append(self._count_signal)
            self._fire_key(key, presence=not existed, to_trigger=to_trigger)
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()
        return True

    def remove(self, key: K) -> bool:
        to_trigger: list[Signal] = []
        with self._col_lock:
            if key not in self._entries:
                return False
            del self._entries[key]
            self._value = self._picture(DictionaryVersion(self._entries, self._value_equals))
            to_trigger.append(self._count_signal)
            self._fire_key(key, presence=True, to_trigger=to_trigger)
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()
        return True

    def __delitem__(self, key: K) -> None:
        if not self.remove(key):
            raise KeyError(key)

    def clear(self) -> None:
        to_trigger: list[Signal] = []
        with self._col_lock:
            if not self._entries:
                return
            old_keys = list(self._entries.keys())
            self._entries.clear()
            self._value = self._picture(DictionaryVersion(self._entries, self._value_equals))
            to_trigger.append(self._count_signal)
            for k in old_keys:
                self._fire_key(k, presence=True, to_trigger=to_trigger)
        for sig in to_trigger:
            sig.trigger_reactions()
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
            nxt = self._entries.copy()
            for ch in recipe:
                if kind_of(ch) == ChangeKind.REMOVED:
                    key = field(ch, "key")
                    if key not in nxt:
                        raise ReactiveException("Apply cannot remove a key that is not in the dictionary.")
                    del nxt[key]
            for ch in recipe:
                if kind_of(ch) == ChangeKind.ADDED:
                    key = field(ch, "key")
                    if key in nxt:
                        raise ReactiveException("Apply cannot add a key that is already in the dictionary.")
                    nxt[key] = field(ch, "value")
            for ch in recipe:
                if kind_of(ch) == ChangeKind.UPDATED:
                    key = field(ch, "key")
                    if key not in nxt:
                        raise ReactiveException("Apply cannot update a key that is not in the dictionary.")
                    val = field(ch, "value")
                    if not self._value_equals(nxt[key], val):
                        nxt[key] = val
            old = self._entries
            touched_presence: list[K] = []
            touched_value: list[K] = []
            for k in nxt.keys():
                if k not in old:
                    touched_presence.append(k)
                    touched_value.append(k)
                elif not self._value_equals(old[k], nxt[k]):
                    touched_value.append(k)
            for k in old.keys():
                if k not in nxt:
                    touched_presence.append(k)
                    touched_value.append(k)
            if not touched_value:
                return False
            self._entries = nxt
            self._value = self._picture(DictionaryVersion(self._entries, self._value_equals))
            for k in touched_presence:
                ek = EqKey(k)
                if ek in self._presence_signals:
                    to_trigger.append(self._presence_signals[ek])
            for k in touched_value:
                ek = EqKey(k)
                if ek in self._key_signals:
                    to_trigger.append(self._key_signals[ek])
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()
        return True

    def set_value(self, _new_value: Any) -> bool:
        raise TypeError('Use set(key, value) to write a dictionary entry.')

    def exchange(self, _new_value: Any) -> tuple[bool, Any]:
        raise TypeError('Use set(key, value) to write a dictionary entry.')
