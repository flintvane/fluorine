"""Equality-aware key maps so dict/set-backed collections follow default_equals (NaN == NaN)."""

from __future__ import annotations

import math
from collections.abc import Iterator
from typing import Any

_NAN_HASH = 0x7FC00001


def _is_nan(k: Any) -> bool:
    return isinstance(k, float) and math.isnan(k)


class EqKey:
    """Wraps a key so Python dict/set membership uses default_equals semantics."""

    __slots__ = ("key",)

    def __init__(self, key: Any) -> None:
        self.key = key

    def __hash__(self) -> int:
        k = self.key
        if _is_nan(k):
            return _NAN_HASH
        return hash(k)

    def __eq__(self, other: object) -> bool:
        if not isinstance(other, EqKey):
            return NotImplemented
        a, b = self.key, other.key
        if a is b:
            return True
        if _is_nan(a) and _is_nan(b):
            return True
        return bool(a == b)


class EqMap:
    """Mapping from keys to values keyed by default_equals. Keeps the first stored key instance."""

    __slots__ = ("_d",)

    def __init__(self, items: Any = ()) -> None:
        self._d: dict[EqKey, tuple[Any, Any]] = {}
        if isinstance(items, dict):
            items = items.items()
        elif hasattr(items, "items") and not isinstance(items, (list, tuple)):
            items = items.items()
        for k, v in items:
            self[k] = v

    def __contains__(self, key: object) -> bool:
        return EqKey(key) in self._d

    def __getitem__(self, key: Any) -> Any:
        return self._d[EqKey(key)][1]

    def get(self, key: Any, default: Any = None) -> Any:
        item = self._d.get(EqKey(key))
        return default if item is None else item[1]

    def stored_key(self, key: Any) -> Any:
        item = self._d.get(EqKey(key))
        return key if item is None else item[0]

    def __setitem__(self, key: Any, value: Any) -> None:
        ek = EqKey(key)
        old = self._d.get(ek)
        self._d[ek] = (old[0] if old is not None else key, value)

    def __delitem__(self, key: Any) -> None:
        del self._d[EqKey(key)]

    def pop(self, key: Any, default: Any = None) -> Any:
        item = self._d.pop(EqKey(key), None)
        return default if item is None else item[1]

    def __len__(self) -> int:
        return len(self._d)

    def clear(self) -> None:
        self._d.clear()

    def keys(self) -> list[Any]:
        return [k for k, _ in self._d.values()]

    def values(self) -> list[Any]:
        return [v for _, v in self._d.values()]

    def items(self) -> list[tuple[Any, Any]]:
        return list(self._d.values())

    def __iter__(self) -> Iterator[Any]:
        return (k for k, _ in self._d.values())

    def plain(self) -> dict[Any, Any]:
        return {k: v for k, v in self._d.values()}

    def copy(self) -> "EqMap":
        m = EqMap()
        m._d = dict(self._d)
        return m


class EqSet:
    """Set keyed by default_equals. Keeps the first stored instance."""

    __slots__ = ("_d",)

    def __init__(self, items: Any = ()) -> None:
        self._d: dict[EqKey, Any] = {}
        for item in items:
            self.add(item)

    def __contains__(self, item: object) -> bool:
        return EqKey(item) in self._d

    def add(self, item: Any) -> None:
        ek = EqKey(item)
        if ek not in self._d:
            self._d[ek] = item

    def remove(self, item: Any) -> None:
        del self._d[EqKey(item)]

    def replace(self, item: Any) -> bool:
        """Store item in place of the equal stored instance. False if absent."""
        ek = EqKey(item)
        if ek not in self._d:
            return False
        self._d[ek] = item
        return True

    def stored(self, item: Any) -> Any:
        return self._d.get(EqKey(item), item)

    def __len__(self) -> int:
        return len(self._d)

    def clear(self) -> None:
        self._d.clear()

    def __iter__(self) -> Iterator[Any]:
        return iter(list(self._d.values()))

    def frozen(self) -> frozenset[Any]:
        # frozenset uses Python equality, which already treats NaN as unequal to itself,
        # so keep a tuple-backed view instead when NaN matters. frozenset is fine for
        # membership only if callers compare with default_equals; see EqFrozen.
        return frozenset(self._d.values())

    def copy(self) -> "EqSet":
        s = EqSet()
        s._d = dict(self._d)
        return s


def check_index(index: Any) -> int:
    """Validate a list/array index. Negative and non-integer indexes raise before recording."""
    if isinstance(index, bool) or not isinstance(index, int):
        raise TypeError("index must be an integer")
    if index < 0:
        raise IndexError("index out of range")
    return index


class MatchSet:
    """Set whose membership uses a custom equals function, scanning stored items."""

    __slots__ = ("_items", "_equals")

    def __init__(self, items: Any = (), equals: Any = None) -> None:
        self._items: list[Any] = []
        self._equals = equals
        for item in items:
            self.add(item)

    def _index(self, item: Any) -> int:
        for i, stored in enumerate(self._items):
            if stored is item or self._equals(item, stored):
                return i
        return -1

    def __contains__(self, item: object) -> bool:
        return self._index(item) >= 0

    def add(self, item: Any) -> None:
        if self._index(item) < 0:
            self._items.append(item)

    def remove(self, item: Any) -> None:
        i = self._index(item)
        if i < 0:
            raise KeyError(item)
        del self._items[i]

    def replace(self, item: Any) -> bool:
        i = self._index(item)
        if i < 0:
            return False
        self._items[i] = item
        return True

    def stored(self, item: Any) -> Any:
        i = self._index(item)
        return item if i < 0 else self._items[i]

    def __len__(self) -> int:
        return len(self._items)

    def clear(self) -> None:
        self._items.clear()

    def __iter__(self) -> Any:
        return iter(list(self._items))

    def copy(self) -> "MatchSet":
        s = MatchSet((), self._equals)
        s._items = list(self._items)
        return s
