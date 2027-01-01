"""Persistent B+ tree with structural sharing and O(changed) diff."""

from __future__ import annotations

import math
from collections.abc import Callable, Iterator
from dataclasses import dataclass
from typing import Any

MAX_ITEMS = 5
MIN_ITEMS = 2


def default_compare(a: Any, b: Any) -> int:
    """Default ordering for sorted collections: None first, then NaN, then < / >."""
    if a is b:
        return 0
    if a is None:
        return -1
    if b is None:
        return 1
    if isinstance(a, float) and isinstance(b, float):
        a_nan = math.isnan(a)
        b_nan = math.isnan(b)
        if a_nan and b_nan:
            return 0
        if a_nan:
            return -1
        if b_nan:
            return 1
    if a < b:
        return -1
    if a > b:
        return 1
    return 0


class Leaf:
    """Immutable leaf block holding 1..MAX_ITEMS sorted items."""

    __slots__ = ("items", "count", "first", "last")

    def __init__(self, items: tuple[Any, ...]) -> None:
        self.items: tuple[Any, ...] = items
        self.count: int = len(items)
        self.first: Any = items[0]
        self.last: Any = items[-1]


class Branch:
    """Immutable internal block holding 2..MAX_ITEMS child blocks."""

    __slots__ = ("children", "count", "first", "last")

    def __init__(self, children: tuple[Leaf | Branch, ...]) -> None:
        self.children: tuple[Leaf | Branch, ...] = children
        self.count: int = sum(c.count for c in children)
        self.first: Any = children[0].first
        self.last: Any = children[-1].last


Node = Leaf | Branch


@dataclass(frozen=True, slots=True)
class FindResult:
    found: bool
    item: Any = None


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
    item: Any = None


def count(root: Node | None) -> int:
    return 0 if root is None else root.count


def find(root: Node | None, target: Any, compare: Callable[[Any, Any], int]) -> FindResult:
    node = root
    while node is not None:
        if isinstance(node, Leaf):
            items = node.items
            lo, hi = 0, len(items) - 1
            while lo <= hi:
                mid = (lo + hi) >> 1
                c = compare(target, items[mid])
                if c == 0:
                    return FindResult(True, items[mid])
                if c < 0:
                    hi = mid - 1
                else:
                    lo = mid + 1
            return FindResult(False, None)
        children = node.children
        idx = len(children) - 1
        for i in range(len(children) - 1):
            if compare(target, children[i].last) <= 0:
                idx = i
                break
        node = children[idx]
    return FindResult(False, None)


def at_index(root: Node | None, index: int) -> Any:
    if root is None or index < 0 or index >= root.count:
        raise IndexError("index out of range")
    node: Node = root
    rem = index
    while isinstance(node, Branch):
        for child in node.children:
            if rem < child.count:
                node = child
                break
            rem -= child.count
    return node.items[rem]


def iterate(root: Node | None) -> Iterator[Any]:
    if root is None:
        return
    if isinstance(root, Leaf):
        yield from root.items
    else:
        for child in root.children:
            yield from iterate(child)


def add(
    root: Node | None,
    item: Any,
    compare: Callable[[Any, Any], int],
    replace: Callable[[Any, Any], tuple[bool, Any]] | None = None,
) -> AddResult:
    if root is None:
        return AddResult(Leaf((item,)), True, True, None)
    node, split, changed, inserted, prev = _add_node(root, item, compare, replace)
    if not changed:
        return AddResult(root, False, False, prev)
    next_root: Node = Branch((node, split)) if split is not None else node
    return AddResult(next_root, True, inserted, prev)


def _add_node(
    node: Node,
    item: Any,
    compare: Callable[[Any, Any], int],
    replace: Callable[[Any, Any], tuple[bool, Any]] | None,
) -> tuple[Node, Node | None, bool, bool, Any]:
    if isinstance(node, Leaf):
        items = node.items
        lo, hi = 0, len(items) - 1
        while lo <= hi:
            mid = (lo + hi) >> 1
            c = compare(item, items[mid])
            if c == 0:
                existing = items[mid]
                if replace is None:
                    return (node, None, False, False, existing)
                should_replace, stored = replace(existing, item)
                if not should_replace:
                    return (node, None, False, False, existing)
                next_items = items[:mid] + (stored,) + items[mid + 1 :]
                return (Leaf(next_items), None, True, False, existing)
            if c < 0:
                hi = mid - 1
            else:
                lo = mid + 1
        next_items = items[:lo] + (item,) + items[lo:]
        if len(next_items) <= MAX_ITEMS:
            return (Leaf(next_items), None, True, True, None)
        mid = len(next_items) >> 1
        return (Leaf(next_items[:mid]), Leaf(next_items[mid:]), True, True, None)

    children = node.children
    idx = len(children) - 1
    for i in range(len(children) - 1):
        if compare(item, children[i].last) <= 0:
            idx = i
            break
    new_child, split, changed, inserted, prev = _add_node(children[idx], item, compare, replace)
    if not changed:
        return (node, None, False, False, prev)
    if split is None:
        next_children = children[:idx] + (new_child,) + children[idx + 1 :]
        return (Branch(next_children), None, True, inserted, prev)
    next_children = children[:idx] + (new_child, split) + children[idx + 1 :]
    if len(next_children) <= MAX_ITEMS:
        return (Branch(next_children), None, True, inserted, prev)
    mid = len(next_children) >> 1
    return (Branch(next_children[:mid]), Branch(next_children[mid:]), True, inserted, prev)


def remove(
    root: Node | None,
    target: Any,
    compare: Callable[[Any, Any], int],
) -> RemoveResult:
    if root is None:
        return RemoveResult(None, False, None)
    next_node, removed, item = _remove_node(root, target, compare)
    if not removed:
        return RemoveResult(root, False, None)
    if next_node is None:
        return RemoveResult(None, True, item)
    if isinstance(next_node, Branch) and len(next_node.children) == 1:
        next_node = next_node.children[0]
    return RemoveResult(next_node, True, item)


def _remove_node(
    node: Node,
    target: Any,
    compare: Callable[[Any, Any], int],
) -> tuple[Node | None, bool, Any]:
    if isinstance(node, Leaf):
        items = node.items
        lo, hi = 0, len(items) - 1
        while lo <= hi:
            mid = (lo + hi) >> 1
            c = compare(target, items[mid])
            if c == 0:
                removed_item = items[mid]
                if len(items) == 1:
                    return (None, True, removed_item)
                return (Leaf(items[:mid] + items[mid + 1 :]), True, removed_item)
            if c < 0:
                hi = mid - 1
            else:
                lo = mid + 1
        return (node, False, None)

    children = node.children
    idx = len(children) - 1
    for i in range(len(children) - 1):
        if compare(target, children[i].last) <= 0:
            idx = i
            break
    updated, removed, item = _remove_node(children[idx], target, compare)
    if not removed:
        return (node, False, None)

    if updated is None:
        next_children = list(children[:idx] + children[idx + 1 :])
        if not next_children:
            return (None, True, item)
        return (Branch(tuple(next_children)), True, item)

    next_children = list(children)
    next_children[idx] = updated

    # Rebalance if updated child is underfull
    child_len = len(updated.items) if isinstance(updated, Leaf) else len(updated.children)
    if child_len < MIN_ITEMS and len(next_children) > 1:
        if idx > 0:
            left = next_children[idx - 1]
            left_len = len(left.items) if isinstance(left, Leaf) else len(left.children)
            if left_len > MIN_ITEMS:
                if isinstance(left, Leaf) and isinstance(updated, Leaf):
                    next_children[idx - 1] = Leaf(left.items[:-1])
                    next_children[idx] = Leaf((left.items[-1],) + updated.items)
                elif isinstance(left, Branch) and isinstance(updated, Branch):
                    next_children[idx - 1] = Branch(left.children[:-1])
                    next_children[idx] = Branch((left.children[-1],) + updated.children)
            else:
                if isinstance(left, Leaf) and isinstance(updated, Leaf):
                    merged: Node = Leaf(left.items + updated.items)
                elif isinstance(left, Branch) and isinstance(updated, Branch):
                    merged = Branch(left.children + updated.children)
                else:
                    merged = updated
                next_children[idx - 1 : idx + 1] = [merged]
        else:
            right = next_children[idx + 1]
            right_len = len(right.items) if isinstance(right, Leaf) else len(right.children)
            if right_len > MIN_ITEMS:
                if isinstance(right, Leaf) and isinstance(updated, Leaf):
                    next_children[idx] = Leaf(updated.items + (right.items[0],))
                    next_children[idx + 1] = Leaf(right.items[1:])
                elif isinstance(right, Branch) and isinstance(updated, Branch):
                    next_children[idx] = Branch(updated.children + (right.children[0],))
                    next_children[idx + 1] = Branch(right.children[1:])
            else:
                if isinstance(right, Leaf) and isinstance(updated, Leaf):
                    merged = Leaf(updated.items + right.items)
                elif isinstance(right, Branch) and isinstance(updated, Branch):
                    merged = Branch(updated.children + right.children)
                else:
                    merged = updated
                next_children[idx : idx + 2] = [merged]

    return (Branch(tuple(next_children)), True, item)


def diff(
    older: Node | None,
    newer: Node | None,
    compare: Callable[[Any, Any], int],
    on_added: Callable[[Any], None],
    on_removed: Callable[[Any], None],
    on_matched: Callable[[Any, Any], None] | None = None,
) -> None:
    """Compare two persistent B+ trees, skipping identical shared subtrees in O(1)."""
    if older is newer:
        return
    if older is None:
        for item in iterate(newer):
            on_added(item)
        return
    if newer is None:
        for item in iterate(older):
            on_removed(item)
        return

    # Stream both trees with explicit stacks, skipping shared Node references in O(1).
    old_stack: list[tuple[Node, int]] = [(older, 0)]
    new_stack: list[tuple[Node, int]] = [(newer, 0)]

    def _skip_shared() -> bool:
        if not old_stack or not new_stack:
            return False
        on, oi = old_stack[-1]
        nn, ni = new_stack[-1]
        if oi == 0 and ni == 0 and on is nn:
            old_stack.pop()
            new_stack.pop()
            return True
        return False

    def _next_leaf_item(stack: list[tuple[Node, int]]) -> tuple[bool, Any]:
        while stack:
            node, idx = stack[-1]
            if isinstance(node, Leaf):
                if idx < len(node.items):
                    stack[-1] = (node, idx + 1)
                    return (True, node.items[idx])
                stack.pop()
            else:
                if idx < len(node.children):
                    stack[-1] = (node, idx + 1)
                    stack.append((node.children[idx], 0))
                else:
                    stack.pop()
        return (False, None)

    def _advance_both() -> None:
        # Advance through shared branches whenever both stacks sit at the start of identical nodes
        while _skip_shared():
            pass

    _advance_both()
    has_old, old_item = _next_leaf_item(old_stack)
    has_new, new_item = _next_leaf_item(new_stack)

    while has_old and has_new:
        c = compare(old_item, new_item)
        if c == 0:
            if on_matched is not None:
                on_matched(old_item, new_item)
            _advance_both()
            has_old, old_item = _next_leaf_item(old_stack)
            has_new, new_item = _next_leaf_item(new_stack)
        elif c < 0:
            on_removed(old_item)
            _advance_both()
            has_old, old_item = _next_leaf_item(old_stack)
        else:
            on_added(new_item)
            _advance_both()
            has_new, new_item = _next_leaf_item(new_stack)

    while has_old:
        on_removed(old_item)
        has_old, old_item = _next_leaf_item(old_stack)
    while has_new:
        on_added(new_item)
        has_new, new_item = _next_leaf_item(new_stack)
