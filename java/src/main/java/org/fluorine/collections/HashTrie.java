package org.fluorine.collections;

import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.Deque;
import java.util.Iterator;
import java.util.List;
import java.util.NoSuchElementException;
import java.util.Objects;
import java.util.function.BiPredicate;
import java.util.function.Consumer;
import java.util.function.Function;
import java.util.function.ToIntFunction;

/**
 * Persistent 32-way Hash Array Mapped Trie (HAMT) with structural sharing and subtree-skipping diff.
 *
 * <p>Used as the backing structure for {@link ReactiveHashedSet} and {@link ReactiveHashedDictionary}.
 */
public final class HashTrie {

    static final int BITS = 5;
    static final int MASK = (1 << BITS) - 1; // 31
    static final int MAX_SHIFT = 30;

    private HashTrie() {}

    /** Default 32-bit hash function supporting {@code null} (hashes to 0). */
    public static int defaultHash(Object key) {
        return Objects.hashCode(key);
    }

    /** Immutable HAMT node. */
    public sealed interface Node<E> permits Leaf, Collision, Branch {
        int count();
    }

    /** Single entry leaf node. */
    public static final class Leaf<E> implements Node<E> {
        final int hash;
        final E entry;

        Leaf(int hash, E entry) {
            this.hash = hash;
            this.entry = entry;
        }

        @Override
        public int count() {
            return 1;
        }
    }

    /** Hash-collision bucket holding 2+ entries with identical 32-bit hash. */
    public static final class Collision<E> implements Node<E> {
        final int hash;
        final Object[] entries;

        Collision(int hash, Object[] entries) {
            this.hash = hash;
            this.entries = entries;
        }

        @Override
        public int count() {
            return entries.length;
        }
    }

    /** Bitmap-indexed 32-way branch node. */
    public static final class Branch<E> implements Node<E> {
        final int bitmap;
        final Node<E>[] children;
        final int totalCount;

        Branch(int bitmap, Node<E>[] children) {
            this.bitmap = bitmap;
            this.children = children;
            int sum = 0;
            for (Node<E> c : children) {
                sum += c.count();
            }
            this.totalCount = sum;
        }

        @Override
        public int count() {
            return totalCount;
        }
    }

    public record FindResult<E>(boolean found, E entry) {}

    public record AddResult<E>(Node<E> root, boolean changed, boolean replaced, E previous) {}

    public record RemoveResult<E>(Node<E> root, boolean removed, E previous) {}

    public record DiffEntry<E>(ChangeKind kind, E oldEntry, E newEntry) {}

    /** Returns the number of entries in the trie. */
    public static <E> int count(Node<E> root) {
        return root == null ? 0 : root.count();
    }

    private static int bitPos(int hash, int shift) {
        return 1 << ((hash >>> shift) & MASK);
    }

    private static int index(int bitmap, int bit) {
        return Integer.bitCount(bitmap & (bit - 1));
    }

    /** Looks up {@code key} in {@code root}. */
    @SuppressWarnings("unchecked")
    public static <K, E> FindResult<E> find(
            Node<E> root,
            K key,
            ToIntFunction<? super K> hashFn,
            Function<? super E, ? extends K> keyOf,
            BiPredicate<? super K, ? super K> keyEquals) {
        if (root == null) {
            return new FindResult<>(false, null);
        }
        int h = hashFn.applyAsInt(key);
        Node<E> node = root;
        int shift = 0;
        while (node != null) {
            if (node instanceof Leaf<E> leaf) {
                if (leaf.hash == h && keyEquals.test(key, keyOf.apply(leaf.entry))) {
                    return new FindResult<>(true, leaf.entry);
                }
                return new FindResult<>(false, null);
            }
            if (node instanceof Collision<E> col) {
                if (col.hash != h) {
                    return new FindResult<>(false, null);
                }
                for (Object raw : col.entries) {
                    E e = (E) raw;
                    if (keyEquals.test(key, keyOf.apply(e))) {
                        return new FindResult<>(true, e);
                    }
                }
                return new FindResult<>(false, null);
            }
            Branch<E> branch = (Branch<E>) node;
            int bit = bitPos(h, shift);
            if ((branch.bitmap & bit) == 0) {
                return new FindResult<>(false, null);
            }
            node = branch.children[index(branch.bitmap, bit)];
            shift += BITS;
        }
        return new FindResult<>(false, null);
    }

    /** Iterates all entries in deterministic trie order. */
    public static <E> Iterable<E> iterate(Node<E> root) {
        return () -> new TrieIterator<>(root);
    }

    private static final class TrieIterator<E> implements Iterator<E> {
        private final Deque<Object[]> stack = new ArrayDeque<>();
        private E nextItem;
        private boolean hasNext;

        TrieIterator(Node<E> root) {
            if (root != null) {
                stack.push(new Object[]{root, 0});
                advance();
            }
        }

        @SuppressWarnings("unchecked")
        private void advance() {
            hasNext = false;
            nextItem = null;
            while (!stack.isEmpty()) {
                Object[] frame = stack.peek();
                Node<E> node = (Node<E>) frame[0];
                int idx = (int) frame[1];
                if (node instanceof Leaf<E> leaf) {
                    stack.pop();
                    nextItem = leaf.entry;
                    hasNext = true;
                    return;
                }
                if (node instanceof Collision<E> col) {
                    if (idx < col.entries.length) {
                        frame[1] = idx + 1;
                        nextItem = (E) col.entries[idx];
                        hasNext = true;
                        return;
                    }
                    stack.pop();
                } else {
                    Branch<E> branch = (Branch<E>) node;
                    if (idx < branch.children.length) {
                        frame[1] = idx + 1;
                        stack.push(new Object[]{branch.children[idx], 0});
                    } else {
                        stack.pop();
                    }
                }
            }
        }

        @Override
        public boolean hasNext() {
            return hasNext;
        }

        @Override
        public E next() {
            if (!hasNext) {
                throw new NoSuchElementException();
            }
            E item = nextItem;
            advance();
            return item;
        }
    }

    /** Inserts or replaces {@code entry} in {@code root}. */
    public static <K, E> AddResult<E> add(
            Node<E> root,
            E entry,
            ToIntFunction<? super K> hashFn,
            Function<? super E, ? extends K> keyOf,
            BiPredicate<? super K, ? super K> keyEquals,
            boolean replaceExisting,
            BiPredicate<? super E, ? super E> sameValue) {
        K key = keyOf.apply(entry);
        int h = hashFn.applyAsInt(key);
        if (root == null) {
            return new AddResult<>(new Leaf<>(h, entry), true, false, null);
        }
        return addAt(root, h, key, entry, 0, keyOf, keyEquals, replaceExisting, sameValue);
    }

    @SuppressWarnings("unchecked")
    private static <K, E> AddResult<E> addAt(
            Node<E> node,
            int h,
            K key,
            E entry,
            int shift,
            Function<? super E, ? extends K> keyOf,
            BiPredicate<? super K, ? super K> keyEquals,
            boolean replaceExisting,
            BiPredicate<? super E, ? super E> sameValue) {
        if (node instanceof Leaf<E> leaf) {
            if (leaf.hash == h) {
                if (keyEquals.test(key, keyOf.apply(leaf.entry))) {
                    if (!replaceExisting) {
                        return new AddResult<>(leaf, false, false, leaf.entry);
                    }
                    if (sameValue != null && sameValue.test(leaf.entry, entry)) {
                        return new AddResult<>(leaf, false, false, leaf.entry);
                    }
                    return new AddResult<>(new Leaf<>(h, entry), true, true, leaf.entry);
                }
                return new AddResult<>(new Collision<>(h, new Object[]{leaf.entry, entry}), true, false, null);
            }
            return new AddResult<>(mergeTwo(leaf, new Leaf<>(h, entry), shift), true, false, null);
        }

        if (node instanceof Collision<E> col) {
            if (col.hash == h) {
                Object[] entries = col.entries;
                for (int i = 0; i < entries.length; i++) {
                    E existing = (E) entries[i];
                    if (keyEquals.test(key, keyOf.apply(existing))) {
                        if (!replaceExisting) {
                            return new AddResult<>(col, false, false, existing);
                        }
                        if (sameValue != null && sameValue.test(existing, entry)) {
                            return new AddResult<>(col, false, false, existing);
                        }
                        Object[] next = entries.clone();
                        next[i] = entry;
                        return new AddResult<>(new Collision<>(h, next), true, true, existing);
                    }
                }
                Object[] next = new Object[entries.length + 1];
                System.arraycopy(entries, 0, next, 0, entries.length);
                next[entries.length] = entry;
                return new AddResult<>(new Collision<>(h, next), true, false, null);
            }
            return new AddResult<>(mergeTwo(col, new Leaf<>(h, entry), shift), true, false, null);
        }

        Branch<E> branch = (Branch<E>) node;
        int bit = bitPos(h, shift);
        int idx = index(branch.bitmap, bit);
        if ((branch.bitmap & bit) == 0) {
            Node<E>[] next = (Node<E>[]) new Node<?>[branch.children.length + 1];
            System.arraycopy(branch.children, 0, next, 0, idx);
            next[idx] = new Leaf<>(h, entry);
            System.arraycopy(branch.children, idx, next, idx + 1, branch.children.length - idx);
            return new AddResult<>(new Branch<>(branch.bitmap | bit, next), true, false, null);
        }
        AddResult<E> sub = addAt(
                branch.children[idx], h, key, entry, shift + BITS,
                keyOf, keyEquals, replaceExisting, sameValue);
        if (!sub.changed()) {
            return new AddResult<>(branch, false, false, sub.previous());
        }
        Node<E>[] next = branch.children.clone();
        next[idx] = sub.root();
        return new AddResult<>(new Branch<>(branch.bitmap, next), true, sub.replaced(), sub.previous());
    }

    @SuppressWarnings("unchecked")
    private static <E> Branch<E> mergeTwo(Node<E> n1, Leaf<E> n2, int shift) {
        int h1 = n1 instanceof Leaf<E> l ? l.hash : ((Collision<E>) n1).hash;
        int h2 = n2.hash;
        int b1 = bitPos(h1, shift);
        int b2 = bitPos(h2, shift);
        if (b1 == b2) {
            Branch<E> child = mergeTwo(n1, n2, shift + BITS);
            Node<E>[] arr = (Node<E>[]) new Node<?>[]{child};
            return new Branch<>(b1, arr);
        }
        int bit1Unsigned = Integer.compareUnsigned(b1, b2);
        Node<E>[] arr = bit1Unsigned < 0
                ? (Node<E>[]) new Node<?>[]{n1, n2}
                : (Node<E>[]) new Node<?>[]{n2, n1};
        return new Branch<>(b1 | b2, arr);
    }

    /** Removes the entry matching {@code key} from {@code root}. */
    public static <K, E> RemoveResult<E> remove(
            Node<E> root,
            K key,
            ToIntFunction<? super K> hashFn,
            Function<? super E, ? extends K> keyOf,
            BiPredicate<? super K, ? super K> keyEquals) {
        if (root == null) {
            return new RemoveResult<>(null, false, null);
        }
        int h = hashFn.applyAsInt(key);
        return removeAt(root, h, key, 0, keyOf, keyEquals);
    }

    @SuppressWarnings("unchecked")
    private static <K, E> RemoveResult<E> removeAt(
            Node<E> node,
            int h,
            K key,
            int shift,
            Function<? super E, ? extends K> keyOf,
            BiPredicate<? super K, ? super K> keyEquals) {
        if (node instanceof Leaf<E> leaf) {
            if (leaf.hash == h && keyEquals.test(key, keyOf.apply(leaf.entry))) {
                return new RemoveResult<>(null, true, leaf.entry);
            }
            return new RemoveResult<>(leaf, false, null);
        }

        if (node instanceof Collision<E> col) {
            if (col.hash != h) {
                return new RemoveResult<>(col, false, null);
            }
            Object[] entries = col.entries;
            int found = -1;
            for (int i = 0; i < entries.length; i++) {
                if (keyEquals.test(key, keyOf.apply((E) entries[i]))) {
                    found = i;
                    break;
                }
            }
            if (found < 0) {
                return new RemoveResult<>(col, false, null);
            }
            E prev = (E) entries[found];
            if (entries.length == 2) {
                E remaining = (E) entries[1 - found];
                return new RemoveResult<>(new Leaf<>(h, remaining), true, prev);
            }
            Object[] next = new Object[entries.length - 1];
            System.arraycopy(entries, 0, next, 0, found);
            System.arraycopy(entries, found + 1, next, found, entries.length - found - 1);
            return new RemoveResult<>(new Collision<>(h, next), true, prev);
        }

        Branch<E> branch = (Branch<E>) node;
        int bit = bitPos(h, shift);
        if ((branch.bitmap & bit) == 0) {
            return new RemoveResult<>(branch, false, null);
        }
        int idx = index(branch.bitmap, bit);
        RemoveResult<E> sub = removeAt(branch.children[idx], h, key, shift + BITS, keyOf, keyEquals);
        if (!sub.removed()) {
            return new RemoveResult<>(branch, false, null);
        }
        if (sub.root() == null) {
            if (branch.children.length == 1) {
                return new RemoveResult<>(null, true, sub.previous());
            }
            if (branch.children.length == 2) {
                Node<E> only = branch.children[1 - idx];
                if (only instanceof Leaf<E> || only instanceof Collision<E>) {
                    return new RemoveResult<>(only, true, sub.previous());
                }
            }
            Node<E>[] next = (Node<E>[]) new Node<?>[branch.children.length - 1];
            System.arraycopy(branch.children, 0, next, 0, idx);
            System.arraycopy(branch.children, idx + 1, next, idx, branch.children.length - idx - 1);
            return new RemoveResult<>(new Branch<>(branch.bitmap & ~bit, next), true, sub.previous());
        }
        Node<E>[] next = branch.children.clone();
        next[idx] = sub.root();
        return new RemoveResult<>(new Branch<>(branch.bitmap, next), true, sub.previous());
    }

    /**
     * Computes the diff from {@code oldRoot} to {@code newRoot}, skipping identical structurally
     * shared subtrees by reference equality.
     */
    public static <K, E> List<DiffEntry<E>> diff(
            Node<E> oldRoot,
            Node<E> newRoot,
            Function<? super E, ? extends K> keyOf,
            BiPredicate<? super K, ? super K> keyEquals,
            BiPredicate<? super E, ? super E> sameValue) {
        List<DiffEntry<E>> out = new ArrayList<>();
        diffAt(oldRoot, newRoot, 0, keyOf, keyEquals, sameValue, out::add);
        return out;
    }

    /** Streaming version of {@link #diff(Node, Node, Function, BiPredicate, BiPredicate)}. */
    public static <K, E> void diff(
            Node<E> oldRoot,
            Node<E> newRoot,
            Function<? super E, ? extends K> keyOf,
            BiPredicate<? super K, ? super K> keyEquals,
            BiPredicate<? super E, ? super E> sameValue,
            Consumer<DiffEntry<E>> sink) {
        diffAt(oldRoot, newRoot, 0, keyOf, keyEquals, sameValue, sink);
    }

    @SuppressWarnings("unchecked")
    private static <K, E> void diffAt(
            Node<E> oldNode,
            Node<E> newNode,
            int shift,
            Function<? super E, ? extends K> keyOf,
            BiPredicate<? super K, ? super K> keyEquals,
            BiPredicate<? super E, ? super E> sameValue,
            Consumer<DiffEntry<E>> sink) {
        if (oldNode == newNode) {
            return;
        }
        if (oldNode == null) {
            for (E e : iterate(newNode)) {
                sink.accept(new DiffEntry<>(ChangeKind.ADDED, null, e));
            }
            return;
        }
        if (newNode == null) {
            for (E e : iterate(oldNode)) {
                sink.accept(new DiffEntry<>(ChangeKind.REMOVED, e, null));
            }
            return;
        }

        if (oldNode instanceof Branch<E> ob && newNode instanceof Branch<E> nb) {
            int combined = ob.bitmap | nb.bitmap;
            while (combined != 0) {
                int bit = Integer.lowestOneBit(combined);
                combined ^= bit;
                Node<E> oc = (ob.bitmap & bit) != 0 ? ob.children[index(ob.bitmap, bit)] : null;
                Node<E> nc = (nb.bitmap & bit) != 0 ? nb.children[index(nb.bitmap, bit)] : null;
                diffAt(oc, nc, shift + BITS, keyOf, keyEquals, sameValue, sink);
            }
            return;
        }

        // At least one side is a Leaf or Collision: match entries by key.
        List<E> oldEntries = new ArrayList<>();
        for (E e : iterate(oldNode)) {
            oldEntries.add(e);
        }
        List<E> newEntries = new ArrayList<>();
        for (E e : iterate(newNode)) {
            newEntries.add(e);
        }
        boolean[] matchedNew = new boolean[newEntries.size()];
        for (E oe : oldEntries) {
            K ok = keyOf.apply(oe);
            int found = -1;
            for (int j = 0; j < newEntries.size(); j++) {
                if (!matchedNew[j] && keyEquals.test(ok, keyOf.apply(newEntries.get(j)))) {
                    found = j;
                    break;
                }
            }
            if (found < 0) {
                sink.accept(new DiffEntry<>(ChangeKind.REMOVED, oe, null));
            } else {
                matchedNew[found] = true;
                E ne = newEntries.get(found);
                boolean eq = sameValue != null ? sameValue.test(oe, ne) : Objects.equals(oe, ne);
                if (!eq) {
                    sink.accept(new DiffEntry<>(ChangeKind.UPDATED, oe, ne));
                }
            }
        }
        for (int j = 0; j < newEntries.size(); j++) {
            if (!matchedNew[j]) {
                sink.accept(new DiffEntry<>(ChangeKind.ADDED, null, newEntries.get(j)));
            }
        }
    }
}
