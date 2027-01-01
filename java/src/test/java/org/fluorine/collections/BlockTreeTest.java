package org.fluorine.collections;

import static org.junit.jupiter.api.Assertions.*;

import java.util.ArrayList;
import java.util.Comparator;
import java.util.List;
import org.junit.jupiter.api.Test;

class BlockTreeTest {

    private static final Comparator<Integer> INT_CMP = Integer::compare;

    @Test
    void insertFindIterateAndIndexAcrossSplits() {
        BlockTree.Node<Integer> root = null;
        for (int i = 100; i >= 1; i--) {
            var res = BlockTree.add(root, i, INT_CMP, false, null);
            assertTrue(res.changed());
            root = res.root();
        }
        assertEquals(100, BlockTree.count(root));

        List<Integer> items = new ArrayList<>();
        BlockTree.iterate(root).forEach(items::add);
        assertEquals(100, items.size());
        for (int i = 0; i < 100; i++) {
            assertEquals(i + 1, items.get(i));
            assertEquals(i + 1, BlockTree.atIndex(root, i));
            var f = BlockTree.find(root, i + 1, INT_CMP);
            assertTrue(f.found());
            assertEquals(i + 1, f.item());
        }
        assertFalse(BlockTree.find(root, 0, INT_CMP).found());
        assertFalse(BlockTree.find(root, 101, INT_CMP).found());
    }

    @Test
    void structuralSharingAndDiff() {
        BlockTree.Node<Integer> v1 = null;
        for (int i = 0; i < 50; i++) {
            v1 = BlockTree.add(v1, i, INT_CMP, false, null).root();
        }
        BlockTree.Node<Integer> v2 = BlockTree.add(v1, 100, INT_CMP, false, null).root();
        v2 = BlockTree.remove(v2, 10, INT_CMP).root();

        // v1 is untouched
        assertEquals(50, BlockTree.count(v1));
        assertTrue(BlockTree.find(v1, 10, INT_CMP).found());
        assertFalse(BlockTree.find(v1, 100, INT_CMP).found());

        var diff = BlockTree.diff(v1, v2, INT_CMP, null);
        assertEquals(2, diff.size());
        assertEquals(ChangeKind.REMOVED, diff.get(0).kind());
        assertEquals(10, diff.get(0).oldItem());
        assertEquals(ChangeKind.ADDED, diff.get(1).kind());
        assertEquals(100, diff.get(1).newItem());

        assertTrue(BlockTree.diff(v1, v1, INT_CMP, null).isEmpty());
    }

    @Test
    void removeAllItemsRebalancesCleanly() {
        BlockTree.Node<Integer> root = null;
        for (int i = 0; i < 60; i++) {
            root = BlockTree.add(root, i, INT_CMP, false, null).root();
        }
        for (int i = 0; i < 60; i++) {
            var r = BlockTree.remove(root, i, INT_CMP);
            assertTrue(r.removed());
            assertEquals(i, r.previous());
            root = r.root();
            assertEquals(59 - i, BlockTree.count(root));
        }
        assertNull(root);
    }

    @Test
    void replaceExistingReportsUpdateInDiff() {
        record Entry(String k, int v) {}
        Comparator<Entry> cmp = Comparator.comparing(Entry::k);
        BlockTree.Node<Entry> v1 = BlockTree.add(null, new Entry("a", 1), cmp, true, null).root();
        v1 = BlockTree.add(v1, new Entry("b", 2), cmp, true, null).root();

        var noChange = BlockTree.add(v1, new Entry("a", 1), cmp, true, (x, y) -> x.v() == y.v());
        assertFalse(noChange.changed());

        var updated = BlockTree.add(v1, new Entry("a", 99), cmp, true, (x, y) -> x.v() == y.v());
        assertTrue(updated.changed());
        assertTrue(updated.replaced());
        assertEquals(1, updated.previous().v());

        var diff = BlockTree.diff(v1, updated.root(), cmp, (x, y) -> x.v() == y.v());
        assertEquals(1, diff.size());
        assertEquals(ChangeKind.UPDATED, diff.get(0).kind());
        assertEquals(1, diff.get(0).oldItem().v());
        assertEquals(99, diff.get(0).newItem().v());
    }
}
