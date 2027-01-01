from __future__ import annotations

import random

from fluorine import block_tree as bt


def test_block_tree_insert_find_iterate_and_remove():
    root = None
    vals = list(range(100))
    rng = random.Random(42)
    rng.shuffle(vals)

    for v in vals:
        res = bt.add(root, v, bt.default_compare)
        assert res.changed is True
        assert res.inserted is True
        root = res.root

    assert bt.count(root) == 100
    assert list(bt.iterate(root)) == list(range(100))
    for i in range(100):
        assert bt.find(root, i, bt.default_compare).found is True
        assert bt.at_index(root, i) == i
    assert bt.find(root, 101, bt.default_compare).found is False

    # Duplicate insert without replace is no-op
    dup = bt.add(root, 50, bt.default_compare)
    assert dup.changed is False
    assert dup.root is root

    # Snapshot stays immutable across removals
    snapshot = root
    rng.shuffle(vals)
    for v in vals[:70]:
        rem = bt.remove(root, v, bt.default_compare)
        assert rem.removed is True
        assert rem.item == v
        root = rem.root

    assert bt.count(snapshot) == 100
    assert bt.count(root) == 30
    assert list(bt.iterate(root)) == sorted(vals[70:])


def test_block_tree_diff_and_structural_sharing():
    root1 = None
    for i in range(200):
        root1 = bt.add(root1, (i, f"v{i}"), lambda a, b: bt.default_compare(a[0], b[0])).root

    root2 = root1
    cmp = lambda a, b: bt.default_compare(a[0], b[0])
    root2 = bt.remove(root2, (10, ""), cmp).root
    root2 = bt.remove(root2, (150, ""), cmp).root
    root2 = bt.add(root2, (50, "updated"), cmp, replace=lambda old, new: (old[1] != new[1], new)).root
    root2 = bt.add(root2, (205, "new"), cmp).root

    added, removed, updated = [], [], []
    bt.diff(
        root1,
        root2,
        cmp,
        on_added=added.append,
        on_removed=removed.append,
        on_matched=lambda o, n: updated.append((o, n)) if o[1] != n[1] else None,
    )
    assert added == [(205, "new")]
    assert removed == [(10, "v10"), (150, "v150")]
    assert updated == [((50, "v50"), (50, "updated"))]
