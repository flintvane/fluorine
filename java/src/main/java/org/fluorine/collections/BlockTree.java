package org.fluorine.collections;

import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.Deque;
import java.util.Iterator;
import java.util.List;
import java.util.NoSuchElementException;
import java.util.Objects;
import java.util.function.BiPredicate;
import java.util.function.Consumer;

/**
 * Persistent B+ tree (block size 2..5) with structural sharing and O(changed) subtree-skipping diff.
 *
 * <p>Used as the backing structure for {@link ReactiveSortedSet} and {@link ReactiveSortedDictionary}.
 */
public final class BlockTree {

    static final int MAX_ITEMS = 5;
    static final int MIN_ITEMS = 2;

    private BlockTree() {}

    /** Default natural-order comparator supporting {@code Comparable} values and {@code null} first. */
    @SuppressWarnings({"unchecked", "rawtypes"})
    public static <T> int defaultCompare(T a, T b) {
        if (a == b) {
            return 0;
        }
        if (a == null) {
            return -1;
        }
        if (b == null) {
            return 1;
        }
        if (a instanceof Double da && b instanceof Double db) {
            return Double.compare(da, db);
        }
        if (a instanceof Float fa && b instanceof Float fb) {
            return Float.compare(fa, fb);
        }
        return ((Comparable) a).compareTo(b);
    }

    /** Immutable tree node (either {@link Leaf} or {@link Branch}). */
    public sealed interface Node<E> permits Leaf, Branch {
        int count();
        E maxItem();
    }

    /** Leaf node holding 1..MAX_ITEMS sorted entries. */
    public static final class Leaf<E> implements Node<E> {
        final Object[] items;

        Leaf(Object[] items) {
            this.items = items;
        }

        @Override
        public int count() {
            return items.length;
        }

        @Override
        @SuppressWarnings("unchecked")
        public E maxItem() {
            return (E) items[items.length - 1];
        }
    }

    /** Internal branch node holding 2..MAX_ITEMS child nodes. */
    public static final class Branch<E> implements Node<E> {
        final Node<E>[] children;
        final int totalCount;
        final E maxItem;

        Branch(Node<E>[] children) {
            this.children = children;
            int sum = 0;
            for (Node<E> c : children) {
                sum += c.count();
            }
            this.totalCount = sum;
            this.maxItem = children[children.length - 1].maxItem();
        }

        @Override
        public int count() {
            return totalCount;
        }

        @Override
        public E maxItem() {
            return maxItem;
        }
    }

    public record FindResult<E>(boolean found, E item) {}

    public record AddResult<E>(Node<E> root, boolean changed, boolean replaced, E previous) {}

    public record RemoveResult<E>(Node<E> root, boolean removed, E previous) {}

    public record DiffEntry<E>(ChangeKind kind, E oldItem, E newItem) {}

    /** Returns total number of items in the tree. */
    public static <E> int count(Node<E> root) {
        return root == null ? 0 : root.count();
    }

    /** Finds an entry matching {@code target} under {@code compare}. */
    @SuppressWarnings("unchecked")
    public static <E> FindResult<E> find(Node<E> root, E target, Comparator<? super E> compare) {
        Node<E> node = root;
        while (node != null) {
            if (node instanceof Leaf<E> leaf) {
                int lo = 0;
                int hi = leaf.items.length - 1;
                while (lo <= hi) {
                    int mid = (lo + hi) >>> 1;
                    E cur = (E) leaf.items[mid];
                    int cmp = compare.compare(target, cur);
                    if (cmp == 0) {
                        return new FindResult<>(true, cur);
                    }
                    if (cmp < 0) {
                        hi = mid - 1;
                    } else {
                        lo = mid + 1;
                    }
                }
                return new FindResult<>(false, null);
            }
            Branch<E> branch = (Branch<E>) node;
            Node<E>[] children = branch.children;
            int idx = children.length - 1;
            for (int i = 0; i < children.length - 1; i++) {
                if (compare.compare(target, children[i].maxItem()) <= 0) {
                    idx = i;
                    break;
                }
            }
            node = children[idx];
        }
        return new FindResult<>(false, null);
    }

    /** Returns the item at 0-based {@code index} in sorted order. */
    @SuppressWarnings("unchecked")
    public static <E> E atIndex(Node<E> root, int index) {
        if (root == null || index < 0 || index >= root.count()) {
            throw new IndexOutOfBoundsException("Index " + index + " out of bounds for size " + count(root));
        }
        Node<E> node = root;
        int rem = index;
        while (node instanceof Branch<E> branch) {
            for (Node<E> child : branch.children) {
                int c = child.count();
                if (rem < c) {
                    node = child;
                    break;
                }
                rem -= c;
            }
        }
        return (E) ((Leaf<E>) node).items[rem];
    }

    /** Iterates all items in sorted order. */
    public static <E> Iterable<E> iterate(Node<E> root) {
        return () -> new TreeIterator<>(root);
    }

    private static final class TreeIterator<E> implements Iterator<E> {
        private final Deque<Object[]> stack = new ArrayDeque<>();
        private Object[] currentLeaf;
        private int leafIndex;

        TreeIterator(Node<E> root) {
            pushLeft(root);
        }

        private void pushLeft(Node<E> node) {
            while (node instanceof Branch<E> b) {
                stack.push(new Object[]{b.children, 1});
                node = b.children[0];
            }
            if (node instanceof Leaf<E> l) {
                currentLeaf = l.items;
                leafIndex = 0;
            }
        }

        @Override
        public boolean hasNext() {
            return currentLeaf != null && leafIndex < currentLeaf.length;
        }

        @Override
        @SuppressWarnings("unchecked")
        public E next() {
            if (!hasNext()) {
                throw new NoSuchElementException();
            }
            E item = (E) currentLeaf[leafIndex++];
            if (leafIndex >= currentLeaf.length) {
                currentLeaf = null;
                while (!stack.isEmpty()) {
                    Object[] frame = stack.peek();
                    Node<E>[] children = (Node<E>[]) frame[0];
                    int nextIdx = (int) frame[1];
                    if (nextIdx < children.length) {
                        frame[1] = nextIdx + 1;
                        pushLeft(children[nextIdx]);
                        break;
                    }
                    stack.pop();
                }
            }
            return item;
        }
    }

    private record NodeAdd<E>(Node<E> left, Node<E> right, boolean changed, boolean replaced, E previous) {}

    /**
     * Inserts or replaces {@code item} in {@code root}.
     *
     * @param replaceExisting if {@code false}, an existing equal key is left unchanged
     * @param sameValue optional predicate to detect no-op replacement (if {@code null}, any replacement counts as changed)
     */
    @SuppressWarnings("unchecked")
    public static <E> AddResult<E> add(
            Node<E> root,
            E item,
            Comparator<? super E> compare,
            boolean replaceExisting,
            BiPredicate<? super E, ? super E> sameValue) {
        if (root == null) {
            return new AddResult<>(new Leaf<>(new Object[]{item}), true, false, null);
        }
        NodeAdd<E> res = addNode(root, item, compare, replaceExisting, sameValue);
        if (!res.changed()) {
            return new AddResult<>(root, false, false, res.previous());
        }
        if (res.right() != null) {
            Node<E>[] pair = (Node<E>[]) new Node<?>[]{res.left(), res.right()};
            return new AddResult<>(new Branch<>(pair), true, res.replaced(), res.previous());
        }
        return new AddResult<>(res.left(), true, res.replaced(), res.previous());
    }

    @SuppressWarnings("unchecked")
    private static <E> NodeAdd<E> addNode(
            Node<E> node,
            E item,
            Comparator<? super E> compare,
            boolean replaceExisting,
            BiPredicate<? super E, ? super E> sameValue) {
        if (node instanceof Leaf<E> leaf) {
            Object[] items = leaf.items;
            int lo = 0;
            int hi = items.length - 1;
            while (lo <= hi) {
                int mid = (lo + hi) >>> 1;
                E cur = (E) items[mid];
                int cmp = compare.compare(item, cur);
                if (cmp == 0) {
                    if (!replaceExisting) {
                        return new NodeAdd<>(leaf, null, false, false, cur);
                    }
                    if (sameValue != null && sameValue.test(cur, item)) {
                        return new NodeAdd<>(leaf, null, false, false, cur);
                    }
                    Object[] next = items.clone();
                    next[mid] = item;
                    return new NodeAdd<>(new Leaf<>(next), null, true, true, cur);
                }
                if (cmp < 0) {
                    hi = mid - 1;
                } else {
                    lo = mid + 1;
                }
            }
            int insertPos = lo;
            Object[] next = new Object[items.length + 1];
            System.arraycopy(items, 0, next, 0, insertPos);
            next[insertPos] = item;
            System.arraycopy(items, insertPos, next, insertPos + 1, items.length - insertPos);
            if (next.length <= MAX_ITEMS) {
                return new NodeAdd<>(new Leaf<>(next), null, true, false, null);
            }
            int split = next.length >>> 1;
            Object[] leftItems = new Object[split];
            Object[] rightItems = new Object[next.length - split];
            System.arraycopy(next, 0, leftItems, 0, split);
            System.arraycopy(next, split, rightItems, 0, next.length - split);
            return new NodeAdd<>(new Leaf<>(leftItems), new Leaf<>(rightItems), true, false, null);
        }

        Branch<E> branch = (Branch<E>) node;
        Node<E>[] children = branch.children;
        int idx = children.length - 1;
        for (int i = 0; i < children.length - 1; i++) {
            if (compare.compare(item, children[i].maxItem()) <= 0) {
                idx = i;
                break;
            }
        }
        NodeAdd<E> sub = addNode(children[idx], item, compare, replaceExisting, sameValue);
        if (!sub.changed()) {
            return new NodeAdd<>(branch, null, false, false, sub.previous());
        }
        if (sub.right() == null) {
            Node<E>[] next = children.clone();
            next[idx] = sub.left();
            return new NodeAdd<>(new Branch<>(next), null, true, sub.replaced(), sub.previous());
        }
        Node<E>[] next = (Node<E>[]) new Node<?>[children.length + 1];
        System.arraycopy(children, 0, next, 0, idx);
        next[idx] = sub.left();
        next[idx + 1] = sub.right();
        System.arraycopy(children, idx + 1, next, idx + 2, children.length - idx - 1);
        if (next.length <= MAX_ITEMS) {
            return new NodeAdd<>(new Branch<>(next), null, true, sub.replaced(), sub.previous());
        }
        int split = next.length >>> 1;
        Node<E>[] leftChildren = (Node<E>[]) new Node<?>[split];
        Node<E>[] rightChildren = (Node<E>[]) new Node<?>[next.length - split];
        System.arraycopy(next, 0, leftChildren, 0, split);
        System.arraycopy(next, split, rightChildren, 0, next.length - split);
        return new NodeAdd<>(new Branch<>(leftChildren), new Branch<>(rightChildren), true, sub.replaced(), sub.previous());
    }

    /** Removes the item matching {@code target} from {@code root}. */
    public static <E> RemoveResult<E> remove(Node<E> root, E target, Comparator<? super E> compare) {
        if (root == null) {
            return new RemoveResult<>(null, false, null);
        }
        RemoveResult<E> res = removeNode(root, target, compare);
        if (!res.removed()) {
            return new RemoveResult<>(root, false, null);
        }
        Node<E> next = res.root();
        if (next instanceof Branch<E> b && b.children.length == 1) {
            next = b.children[0];
        }
        return new RemoveResult<>(next, true, res.previous());
    }

    @SuppressWarnings("unchecked")
    private static <E> RemoveResult<E> removeNode(Node<E> node, E target, Comparator<? super E> compare) {
        if (node instanceof Leaf<E> leaf) {
            Object[] items = leaf.items;
            int lo = 0;
            int hi = items.length - 1;
            int found = -1;
            while (lo <= hi) {
                int mid = (lo + hi) >>> 1;
                int cmp = compare.compare(target, (E) items[mid]);
                if (cmp == 0) {
                    found = mid;
                    break;
                }
                if (cmp < 0) {
                    hi = mid - 1;
                } else {
                    lo = mid + 1;
                }
            }
            if (found < 0) {
                return new RemoveResult<>(leaf, false, null);
            }
            E prev = (E) items[found];
            if (items.length == 1) {
                return new RemoveResult<>(null, true, prev);
            }
            Object[] next = new Object[items.length - 1];
            System.arraycopy(items, 0, next, 0, found);
            System.arraycopy(items, found + 1, next, found, items.length - found - 1);
            return new RemoveResult<>(new Leaf<>(next), true, prev);
        }

        Branch<E> branch = (Branch<E>) node;
        Node<E>[] children = branch.children;
        int idx = children.length - 1;
        for (int i = 0; i < children.length - 1; i++) {
            if (compare.compare(target, children[i].maxItem()) <= 0) {
                idx = i;
                break;
            }
        }
        RemoveResult<E> sub = removeNode(children[idx], target, compare);
        if (!sub.removed()) {
            return new RemoveResult<>(branch, false, null);
        }
        Node<E> updatedChild = sub.root();
        if (updatedChild == null) {
            if (children.length == 1) {
                return new RemoveResult<>(null, true, sub.previous());
            }
            Node<E>[] next = (Node<E>[]) new Node<?>[children.length - 1];
            System.arraycopy(children, 0, next, 0, idx);
            System.arraycopy(children, idx + 1, next, idx, children.length - idx - 1);
            return new RemoveResult<>(new Branch<>(next), true, sub.previous());
        }

        Node<E>[] next = children.clone();
        next[idx] = updatedChild;

        // Rebalance if updatedChild underflowed (< MIN_ITEMS)
        if (nodeSize(updatedChild) < MIN_ITEMS && next.length > 1) {
            if (idx > 0) {
                next = rebalancePair(next, idx - 1);
            } else {
                next = rebalancePair(next, 0);
            }
        }
        return new RemoveResult<>(new Branch<>(next), true, sub.previous());
    }

    private static <E> int nodeSize(Node<E> node) {
        return node instanceof Leaf<E> l ? l.items.length : ((Branch<E>) node).children.length;
    }

    @SuppressWarnings("unchecked")
    private static <E> Node<E>[] rebalancePair(Node<E>[] children, int leftIdx) {
        Node<E> left = children[leftIdx];
        Node<E> right = children[leftIdx + 1];
        if (left instanceof Leaf<E> ll && right instanceof Leaf<E> rl) {
            int total = ll.items.length + rl.items.length;
            Object[] combined = new Object[total];
            System.arraycopy(ll.items, 0, combined, 0, ll.items.length);
            System.arraycopy(rl.items, 0, combined, ll.items.length, rl.items.length);
            if (total <= MAX_ITEMS) {
                Node<E>[] res = (Node<E>[]) new Node<?>[children.length - 1];
                System.arraycopy(children, 0, res, 0, leftIdx);
                res[leftIdx] = new Leaf<>(combined);
                System.arraycopy(children, leftIdx + 2, res, leftIdx + 1, children.length - leftIdx - 2);
                return res;
            }
            int split = total >>> 1;
            Object[] a = new Object[split];
            Object[] b = new Object[total - split];
            System.arraycopy(combined, 0, a, 0, split);
            System.arraycopy(combined, split, b, 0, total - split);
            Node<E>[] res = children.clone();
            res[leftIdx] = new Leaf<>(a);
            res[leftIdx + 1] = new Leaf<>(b);
            return res;
        }
        Branch<E> lb = (Branch<E>) left;
        Branch<E> rb = (Branch<E>) right;
        int total = lb.children.length + rb.children.length;
        Node<E>[] combined = (Node<E>[]) new Node<?>[total];
        System.arraycopy(lb.children, 0, combined, 0, lb.children.length);
        System.arraycopy(rb.children, 0, combined, lb.children.length, rb.children.length);
        if (total <= MAX_ITEMS) {
            Node<E>[] res = (Node<E>[]) new Node<?>[children.length - 1];
            System.arraycopy(children, 0, res, 0, leftIdx);
            res[leftIdx] = new Branch<>(combined);
            System.arraycopy(children, leftIdx + 2, res, leftIdx + 1, children.length - leftIdx - 2);
            return res;
        }
        int split = total >>> 1;
        Node<E>[] a = (Node<E>[]) new Node<?>[split];
        Node<E>[] b = (Node<E>[]) new Node<?>[total - split];
        System.arraycopy(combined, 0, a, 0, split);
        System.arraycopy(combined, split, b, 0, total - split);
        Node<E>[] res = children.clone();
        res[leftIdx] = new Branch<>(a);
        res[leftIdx + 1] = new Branch<>(b);
        return res;
    }

    /**
     * Computes the sorted diff from {@code oldRoot} to {@code newRoot}, skipping identical
     * structurally shared subtrees by reference equality.
     */
    public static <E> List<DiffEntry<E>> diff(
            Node<E> oldRoot,
            Node<E> newRoot,
            Comparator<? super E> compare,
            BiPredicate<? super E, ? super E> sameValue) {
        List<DiffEntry<E>> result = new ArrayList<>();
        diff(oldRoot, newRoot, compare, sameValue, result::add);
        return result;
    }

    /**
     * Streaming version of {@link #diff(Node, Node, Comparator, BiPredicate)}.
     */
    public static <E> void diff(
            Node<E> oldRoot,
            Node<E> newRoot,
            Comparator<? super E> compare,
            BiPredicate<? super E, ? super E> sameValue,
            Consumer<DiffEntry<E>> sink) {
        if (oldRoot == newRoot) {
            return;
        }
        if (oldRoot == null) {
            for (E item : iterate(newRoot)) {
                sink.accept(new DiffEntry<>(ChangeKind.ADDED, null, item));
            }
            return;
        }
        if (newRoot == null) {
            for (E item : iterate(oldRoot)) {
                sink.accept(new DiffEntry<>(ChangeKind.REMOVED, item, null));
            }
            return;
        }

        // Two-cursor merge walk that skips shared subtrees whenever both stacks sit on the same Node reference.
        Cursor<E> left = new Cursor<>(oldRoot);
        Cursor<E> right = new Cursor<>(newRoot);

        while (true) {
            skipShared(left, right);
            boolean hasL = left.ensureItem();
            boolean hasR = right.ensureItem();
            if (!hasL && !hasR) {
                return;
            }
            if (!hasL) {
                sink.accept(new DiffEntry<>(ChangeKind.ADDED, null, right.current()));
                right.advanceItem();
                continue;
            }
            if (!hasR) {
                sink.accept(new DiffEntry<>(ChangeKind.REMOVED, left.current(), null));
                left.advanceItem();
                continue;
            }
            E lv = left.current();
            E rv = right.current();
            int cmp = compare.compare(lv, rv);
            if (cmp < 0) {
                sink.accept(new DiffEntry<>(ChangeKind.REMOVED, lv, null));
                left.advanceItem();
            } else if (cmp > 0) {
                sink.accept(new DiffEntry<>(ChangeKind.ADDED, null, rv));
                right.advanceItem();
            } else {
                boolean equal = sameValue != null ? sameValue.test(lv, rv) : Objects.equals(lv, rv);
                if (!equal) {
                    sink.accept(new DiffEntry<>(ChangeKind.UPDATED, lv, rv));
                }
                left.advanceItem();
                right.advanceItem();
            }
        }
    }

    private static <E> void skipShared(Cursor<E> left, Cursor<E> right) {
        while (!left.hasCurrent && !right.hasCurrent && !left.stack.isEmpty() && !right.stack.isEmpty()) {
            Frame<E> lf = left.stack.peek();
            Frame<E> rf = right.stack.peek();
            if (lf.node == rf.node && lf.index == 0 && rf.index == 0) {
                left.stack.pop();
                right.stack.pop();
            } else {
                break;
            }
        }
    }

    private static final class Frame<E> {
        final Node<E> node;
        int index;

        Frame(Node<E> node) {
            this.node = node;
            this.index = 0;
        }
    }

    private static final class Cursor<E> {
        final Deque<Frame<E>> stack = new ArrayDeque<>();
        E currentItem;
        boolean hasCurrent;

        Cursor(Node<E> root) {
            if (root != null) {
                stack.push(new Frame<>(root));
            }
        }

        E current() {
            return currentItem;
        }

        void advanceItem() {
            hasCurrent = false;
            currentItem = null;
        }

        @SuppressWarnings("unchecked")
        boolean ensureItem() {
            if (hasCurrent) {
                return true;
            }
            while (!stack.isEmpty()) {
                Frame<E> top = stack.peek();
                if (top.node instanceof Leaf<E> leaf) {
                    if (top.index < leaf.items.length) {
                        currentItem = (E) leaf.items[top.index++];
                        hasCurrent = true;
                        if (top.index >= leaf.items.length) {
                            stack.pop();
                        }
                        return true;
                    }
                    stack.pop();
                } else {
                    Branch<E> branch = (Branch<E>) top.node;
                    if (top.index < branch.children.length) {
                        Node<E> child = branch.children[top.index++];
                        if (top.index >= branch.children.length) {
                            stack.pop();
                        }
                        stack.push(new Frame<>(child));
                    } else {
                        stack.pop();
                    }
                }
            }
            return false;
        }
    }
}
