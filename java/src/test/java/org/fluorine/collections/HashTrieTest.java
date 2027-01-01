package org.fluorine.collections;

import static org.junit.jupiter.api.Assertions.*;

import java.util.HashSet;
import java.util.Objects;
import java.util.Set;
import java.util.function.Function;
import org.junit.jupiter.api.Test;

class HashTrieTest {

    @Test
    void insertFindIterateRemoveMany() {
        HashTrie.Node<Integer> root = null;
        for (int i = 0; i < 200; i++) {
            var res = HashTrie.add(root, i, HashTrie::defaultHash, Function.identity(), Objects::equals, false, null);
            assertTrue(res.changed());
            root = res.root();
        }
        assertEquals(200, HashTrie.count(root));

        Set<Integer> seen = new HashSet<>();
        HashTrie.iterate(root).forEach(seen::add);
        assertEquals(200, seen.size());
        for (int i = 0; i < 200; i++) {
            var f = HashTrie.find(root, i, HashTrie::defaultHash, Function.identity(), Objects::equals);
            assertTrue(f.found());
            assertEquals(i, f.entry());
        }

        for (int i = 0; i < 200; i++) {
            var r = HashTrie.remove(root, i, HashTrie::defaultHash, Function.identity(), Objects::equals);
            assertTrue(r.removed());
            root = r.root();
            assertEquals(199 - i, HashTrie.count(root));
        }
        assertNull(root);
    }

    @Test
    void hashCollisionsHandledCleanly() {
        record Entry(String k, int v) {}
        HashTrie.Node<Entry> root = null;
        // Force all keys to hash to 42
        for (int i = 0; i < 5; i++) {
            root = HashTrie.add(root, new Entry("k" + i, i), k -> 42, Entry::k, Objects::equals, true, null).root();
        }
        assertEquals(5, HashTrie.count(root));
        assertTrue(HashTrie.find(root, "k3", k -> 42, Entry::k, Objects::equals).found());

        var replaced = HashTrie.add(root, new Entry("k3", 300), k -> 42, Entry::k, Objects::equals, true, (a, b) -> a.v() == b.v());
        assertTrue(replaced.changed());
        assertTrue(replaced.replaced());
        assertEquals(3, replaced.previous().v());

        var diff = HashTrie.diff(root, replaced.root(), Entry::k, Objects::equals, (a, b) -> a.v() == b.v());
        assertEquals(1, diff.size());
        assertEquals(ChangeKind.UPDATED, diff.get(0).kind());
        assertEquals(300, diff.get(0).newEntry().v());

        HashTrie.Node<Entry> cur = replaced.root();
        for (int i = 0; i < 5; i++) {
            cur = HashTrie.remove(cur, "k" + i, k -> 42, Entry::k, Objects::equals).root();
        }
        assertNull(cur);
    }

    @Test
    void structuralSharingAndDiff() {
        HashTrie.Node<String> v1 = null;
        for (int i = 0; i < 80; i++) {
            v1 = HashTrie.add(v1, "item-" + i, HashTrie::defaultHash, Function.identity(), Objects::equals, false, null).root();
        }
        HashTrie.Node<String> v2 = HashTrie.add(v1, "added", HashTrie::defaultHash, Function.identity(), Objects::equals, false, null).root();
        v2 = HashTrie.remove(v2, "item-17", HashTrie::defaultHash, Function.identity(), Objects::equals).root();

        assertEquals(80, HashTrie.count(v1));
        var diff = HashTrie.diff(v1, v2, Function.identity(), Objects::equals, Objects::equals);
        assertEquals(2, diff.size());
        assertTrue(diff.stream().anyMatch(d -> d.kind() == ChangeKind.ADDED && "added".equals(d.newEntry())));
        assertTrue(diff.stream().anyMatch(d -> d.kind() == ChangeKind.REMOVED && "item-17".equals(d.oldEntry())));
    }
}
