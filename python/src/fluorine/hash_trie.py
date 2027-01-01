"""Persistent 32-way HAMT (hash array mapped trie) with structural sharing and O(changed) diff."""

from __future__ import annotations

import math
from collections.abc import Callable, Iterator
from dataclasses import dataclass
from typing import Any

BITS = 5
MASK = (1 << BITS) - 1  # 31
MAX_SHIFT = 30
_NAN_HASH = 0x7FC00001


def default_hash(key: Any) -> int:
    """32-bit unsigned hash consistent with default_equals (NaN hashes identically)."""
    if isinstance(key, float) and math.isnan(key):
        return _NAN_HASH
    return hash(key) & 0xFFFFFFFF


class Leaf:
    __slots__ = ("hash", "entry", "count")

    def __init__(self, h: int, entry: Any) -> None:
        self.hash: int = h
        self.entry: Any = entry
        self.count: int = 1


class Collision:
    __slots__ = ("hash", "entries", "count")

    def __init__(self, h: int, entries: tuple[Any, ...]) -> None:
        self.hash: int = h
        self.entries: tuple[Any, ...] = entries
        self.count: int = len(entries)


class Branch:
    __slots__ = ("bitmap", "children", "count")

    def __init__(self, bitmap: int, children: tuple[Leaf | Collision | Branch, ...]) -> None:
        self.bitmap: int = bitmap
        self.children: tuple[Leaf | Collision | Branch, ...] = children
        self.count: int = sum(c.count for c in children)


Node = Leaf | Collision | Branch


@dataclass(frozen=True, slots=True)
class FindResult:
    found: bool
    entry: Any = None


@dataclass(frozen=True, slots=True)
class AddResult:
    root: Node
    changed: bool
    inserted: bool
    previous: Any = None


@dataclass(frozen=True, slots=True)
class RemoveResult:
    root: Node | None
    removed: bool
    entry: Any = None


def count(root: Node | None) -> int:
    return 0 if root is None else root.count


def _bit_pos(h: int, shift: int) -> int:
    return 1 << ((h >> shift) & MASK)


def _index(bitmap: int, bit: int) -> int:
    return (bitmap & (bit - 1)).bit_count()


def find(
    root: Node | None,
    h: int,
    key: Any,
    key_of: Callable[[Any], Any],
    equals: Callable[[Any, Any], bool],
) -> FindResult:
    return _find_at(root, h, key, 0, key_of, equals)


def _find_at(
    node: Node | None,
    h: int,
    key: Any,
    shift: int,
    key_of: Callable[[Any], Any],
    equals: Callable[[Any, Any], bool],
) -> FindResult:
    while node is not None:
        if isinstance(node, Leaf):
            if node.hash == h and equals(key, key_of(node.entry)):
                return FindResult(True, node.entry)
            return FindResult(False, None)
        if isinstance(node, Collision):
            if node.hash != h:
                return FindResult(False, None)
            for e in node.entries:
                if equals(key, key_of(e)):
                    return FindResult(True, e)
            return FindResult(False, None)
        bit = _bit_pos(h, shift)
        if (node.bitmap & bit) == 0:
            return FindResult(False, None)
        node = node.children[_index(node.bitmap, bit)]
        shift += BITS
    return FindResult(False, None)


def iterate(root: Node | None) -> Iterator[Any]:
    if root is None:
        return
    if isinstance(root, Leaf):
        yield root.entry
    elif isinstance(root, Collision):
        yield from root.entries
    else:
        for child in root.children:
            yield from iterate(child)


def add(
    root: Node | None,
    h: int,
    entry: Any,
    key_of: Callable[[Any], Any],
    equals: Callable[[Any, Any], bool],
    replace: Callable[[Any, Any], tuple[bool, Any]] | None = None,
) -> AddResult:
    if root is None:
        return AddResult(Leaf(h, entry), True, True, None)
    next_node, changed, inserted, prev = _add_at(root, h, entry, 0, key_of, equals, replace)
    if not changed:
        return AddResult(root, False, False, prev)
    return AddResult(next_node, True, inserted, prev)


def _merge_two(n1: Leaf | Collision, n2: Leaf, shift: int) -> Branch:
    b1 = _bit_pos(n1.hash, shift)
    b2 = _bit_pos(n2.hash, shift)
    if b1 == b2:
        child = _merge_two(n1, n2, shift + BITS)
        return Branch(b1, (child,))
    if b1 < b2:
        return Branch(b1 | b2, (n1, n2))
    return Branch(b1 | b2, (n2, n1))


def _add_at(
    node: Node,
    h: int,
    entry: Any,
    shift: int,
    key_of: Callable[[Any], Any],
    equals: Callable[[Any, Any], bool],
    replace: Callable[[Any, Any], tuple[bool, Any]] | None,
) -> tuple[Node, bool, bool, Any]:
    key = key_of(entry)

    if isinstance(node, Leaf):
        if node.hash == h:
            if equals(key, key_of(node.entry)):
                if replace is None:
                    return (node, False, False, node.entry)
                should_replace, stored = replace(node.entry, entry)
                if not should_replace:
                    return (node, False, False, node.entry)
                return (Leaf(h, stored), True, False, node.entry)
            return (Collision(h, (node.entry, entry)), True, True, None)
        return (_merge_two(node, Leaf(h, entry), shift), True, True, None)

    if isinstance(node, Collision):
        if node.hash == h:
            for i, e in enumerate(node.entries):
                if equals(key, key_of(e)):
                    if replace is None:
                        return (node, False, False, e)
                    should_replace, stored = replace(e, entry)
                    if not should_replace:
                        return (node, False, False, e)
                    next_entries = node.entries[:i] + (stored,) + node.entries[i + 1 :]
                    return (Collision(h, next_entries), True, False, e)
            return (Collision(h, node.entries + (entry,)), True, True, None)
        return (_merge_two(node, Leaf(h, entry), shift), True, True, None)

    # Branch
    bit = _bit_pos(h, shift)
    idx = _index(node.bitmap, bit)
    if (node.bitmap & bit) == 0:
        next_children = node.children[:idx] + (Leaf(h, entry),) + node.children[idx:]
        return (Branch(node.bitmap | bit, next_children), True, True, None)

    updated, changed, inserted, prev = _add_at(
        node.children[idx], h, entry, shift + BITS, key_of, equals, replace
    )
    if not changed:
        return (node, False, False, prev)
    next_children = node.children[:idx] + (updated,) + node.children[idx + 1 :]
    return (Branch(node.bitmap, next_children), True, inserted, prev)


def remove(
    root: Node | None,
    h: int,
    key: Any,
    key_of: Callable[[Any], Any],
    equals: Callable[[Any, Any], bool],
) -> RemoveResult:
    if root is None:
        return RemoveResult(None, False, None)
    next_node, removed, entry = _remove_at(root, h, key, 0, key_of, equals)
    if not removed:
        return RemoveResult(root, False, None)
    return RemoveResult(next_node, True, entry)


def _remove_at(
    node: Node,
    h: int,
    key: Any,
    shift: int,
    key_of: Callable[[Any], Any],
    equals: Callable[[Any, Any], bool],
) -> tuple[Node | None, bool, Any]:
    if isinstance(node, Leaf):
        if node.hash == h and equals(key, key_of(node.entry)):
            return (None, True, node.entry)
        return (node, False, None)

    if isinstance(node, Collision):
        if node.hash != h:
            return (node, False, None)
        for i, e in enumerate(node.entries):
            if equals(key, key_of(e)):
                rest = node.entries[:i] + node.entries[i + 1 :]
                if len(rest) == 1:
                    return (Leaf(h, rest[0]), True, e)
                return (Collision(h, rest), True, e)
        return (node, False, None)

    bit = _bit_pos(h, shift)
    if (node.bitmap & bit) == 0:
        return (node, False, None)
    idx = _index(node.bitmap, bit)
    updated, removed, entry = _remove_at(node.children[idx], h, key, shift + BITS, key_of, equals)
    if not removed:
        return (node, False, None)

    if updated is None:
        new_bitmap = node.bitmap & ~bit
        if new_bitmap == 0:
            return (None, True, entry)
        next_children = node.children[:idx] + node.children[idx + 1 :]
        if len(next_children) == 1 and not isinstance(next_children[0], Branch):
            return (next_children[0], True, entry)
        return (Branch(new_bitmap, next_children), True, entry)

    next_children = node.children[:idx] + (updated,) + node.children[idx + 1 :]
    if len(next_children) == 1 and not isinstance(next_children[0], Branch):
        return (next_children[0], True, entry)
    return (Branch(node.bitmap, next_children), True, entry)


def diff(
    older: Node | None,
    newer: Node | None,
    key_of: Callable[[Any], Any],
    equals: Callable[[Any, Any], bool],
    on_added: Callable[[Any], None],
    on_removed: Callable[[Any], None],
    on_matched: Callable[[Any, Any], None] | None = None,
) -> None:
    """Compare two persistent HAMTs, skipping identical shared subtrees in O(1)."""
    _diff_at(older, newer, 0, key_of, equals, on_added, on_removed, on_matched)


def _diff_at(
    older: Node | None,
    newer: Node | None,
    shift: int,
    key_of: Callable[[Any], Any],
    equals: Callable[[Any, Any], bool],
    on_added: Callable[[Any], None],
    on_removed: Callable[[Any], None],
    on_matched: Callable[[Any, Any], None] | None,
) -> None:
    if older is newer:
        return
    if older is None:
        for e in iterate(newer):
            on_added(e)
        return
    if newer is None:
        for e in iterate(older):
            on_removed(e)
        return

    if isinstance(older, Branch) and isinstance(newer, Branch):
        both = older.bitmap | newer.bitmap
        while both:
            bit = both & -both
            both &= ~bit
            in_old = (older.bitmap & bit) != 0
            in_new = (newer.bitmap & bit) != 0
            if in_old and in_new:
                oc = older.children[_index(older.bitmap, bit)]
                nc = newer.children[_index(newer.bitmap, bit)]
                if oc is not nc:
                    _diff_at(oc, nc, shift + BITS, key_of, equals, on_added, on_removed, on_matched)
            elif in_old:
                for e in iterate(older.children[_index(older.bitmap, bit)]):
                    on_removed(e)
            else:
                for e in iterate(newer.children[_index(newer.bitmap, bit)]):
                    on_added(e)
        return

    if isinstance(older, Leaf) and isinstance(newer, Leaf):
        if older.hash == newer.hash and equals(key_of(older.entry), key_of(newer.entry)):
            if on_matched is not None:
                on_matched(older.entry, newer.entry)
        else:
            on_removed(older.entry)
            on_added(newer.entry)
        return

    if not isinstance(older, Branch) and isinstance(newer, Branch):
        old_entries = (older.entry,) if isinstance(older, Leaf) else older.entries
        matched_new: list[Any] = []
        for oe in old_entries:
            res = _find_at(newer, older.hash, key_of(oe), shift, key_of, equals)
            if res.found:
                if on_matched is not None:
                    on_matched(oe, res.entry)
                matched_new.append(res.entry)
            else:
                on_removed(oe)
        for ne in iterate(newer):
            if not any(m is ne for m in matched_new):
                on_added(ne)
        return

    if isinstance(older, Branch) and not isinstance(newer, Branch):
        new_entries = (newer.entry,) if isinstance(newer, Leaf) else newer.entries
        matched_old: list[Any] = []
        for ne in new_entries:
            res = _find_at(older, newer.hash, key_of(ne), shift, key_of, equals)
            if res.found:
                if on_matched is not None:
                    on_matched(res.entry, ne)
                matched_old.append(res.entry)
            else:
                on_added(ne)
        for oe in iterate(older):
            if not any(m is oe for m in matched_old):
                on_removed(oe)
        return

    # Both non-Branch with at least one Collision
    old_entries = (older.entry,) if isinstance(older, Leaf) else older.entries
    new_entries = (newer.entry,) if isinstance(newer, Leaf) else newer.entries
    if older.hash != newer.hash:
        for oe in old_entries:
            on_removed(oe)
        for ne in new_entries:
            on_added(ne)
        return
    matched = [False] * len(new_entries)
    for oe in old_entries:
        ok = key_of(oe)
        found_idx = -1
        for j, ne in enumerate(new_entries):
            if not matched[j] and equals(ok, key_of(ne)):
                found_idx = j
                break
        if found_idx >= 0:
            matched[found_idx] = True
            if on_matched is not None:
                on_matched(oe, new_entries[found_idx])
        else:
            on_removed(oe)
    for j, ne in enumerate(new_entries):
        if not matched[j]:
            on_added(ne)
