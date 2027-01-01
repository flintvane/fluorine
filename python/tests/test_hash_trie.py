from __future__ import annotations

from fluorine import hash_trie as ht
from fluorine.register import default_equals


def test_hash_trie_insert_find_remove_and_collisions():
    root = None
    key_of = lambda e: e[0]

    # Insert 150 entries with normal hashes
    for i in range(150):
        h = ht.default_hash(f"k{i}")
        res = ht.add(root, h, (f"k{i}", i), key_of, default_equals)
        assert res.changed and res.inserted
        root = res.root

    assert ht.count(root) == 150
    for i in range(150):
        r = ht.find(root, ht.default_hash(f"k{i}"), f"k{i}", key_of, default_equals)
        assert r.found and r.entry == (f"k{i}", i)

    # Force hash collisions with identical hash 0x12345678
    for c in ["c1", "c2", "c3"]:
        res = ht.add(root, 0x12345678, (c, c.upper()), key_of, default_equals)
        assert res.changed and res.inserted
        root = res.root

    assert ht.count(root) == 153
    for c in ["c1", "c2", "c3"]:
        r = ht.find(root, 0x12345678, c, key_of, default_equals)
        assert r.found and r.entry == (c, c.upper())

    # Update inside collision node
    upd = ht.add(
        root,
        0x12345678,
        ("c2", "NEW"),
        key_of,
        default_equals,
        replace=lambda o, n: (o[1] != n[1], n),
    )
    assert upd.changed and not upd.inserted
    root2 = upd.root
    assert ht.find(root2, 0x12345678, "c2", key_of, default_equals).entry == ("c2", "NEW")
    assert ht.find(root, 0x12345678, "c2", key_of, default_equals).entry == ("c2", "C2")

    # Remove colliding keys down to single leaf and then empty
    for c in ["c1", "c2", "c3"]:
        rem = ht.remove(root2, 0x12345678, c, key_of, default_equals)
        assert rem.removed
        root2 = rem.root
    assert ht.count(root2) == 150


def test_hash_trie_diff():
    key_of = lambda e: e[0]
    root1 = None
    for i in range(100):
        root1 = ht.add(root1, ht.default_hash(i), (i, i * 10), key_of, default_equals).root

    root2 = root1
    root2 = ht.remove(root2, ht.default_hash(5), 5, key_of, default_equals).root
    root2 = ht.add(
        root2,
        ht.default_hash(20),
        (20, 999),
        key_of,
        default_equals,
        replace=lambda o, n: (o[1] != n[1], n),
    ).root
    root2 = ht.add(root2, ht.default_hash(200), (200, 2000), key_of, default_equals).root

    added, removed, updated = [], [], []
    ht.diff(
        root1,
        root2,
        key_of,
        default_equals,
        on_added=added.append,
        on_removed=removed.append,
        on_matched=lambda o, n: updated.append((o, n)) if o[1] != n[1] else None,
    )
    assert added == [(200, 2000)]
    assert removed == [(5, 50)]
    assert updated == [((20, 200), (20, 999))]
