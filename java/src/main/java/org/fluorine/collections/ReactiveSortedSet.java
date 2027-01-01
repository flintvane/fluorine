package org.fluorine.collections;

import java.util.ArrayList;
import java.util.Collection;
import java.util.Collections;
import java.util.Comparator;
import java.util.Iterator;
import java.util.List;
import org.fluorine.Register;
import org.fluorine.Signal;
import org.fluorine.collections.CollectionChanges.ElementChange;

/**
 * A reactive sorted set backed by a persistent {@link BlockTree} with structural sharing
 * and O(changed) subtree-skipping {@code diff(previous)}.
 *
 * @param <T> element type
 */
public final class ReactiveSortedSet<T> extends ReactiveCollection<ReactiveSortedSet.SortedSetVersion<T>> {

    /** Immutable snapshot of a {@link ReactiveSortedSet}. */
    public static final class SortedSetVersion<T> implements Iterable<T> {
        private Object owner;
        final BlockTree.Node<T> root;
        private final Comparator<? super T> comparator;

        SortedSetVersion(BlockTree.Node<T> root, Comparator<? super T> comparator) {
            this.root = root;
            this.comparator = comparator;
        }

        public int size() {
            return BlockTree.count(root);
        }

        public boolean isEmpty() {
            return root == null;
        }

        public boolean contains(T item) {
            NonNull.element(item);
            return BlockTree.find(root, item, comparator).found();
        }

        public T atIndex(int index) {
            return BlockTree.atIndex(root, index);
        }

        public List<T> items() {
            List<T> out = new ArrayList<>(size());
            BlockTree.iterate(root).forEach(out::add);
            return Collections.unmodifiableList(out);
        }

        @Override
        public Iterator<T> iterator() {
            return BlockTree.iterate(root).iterator();
        }

        /** Computes sorted diff from {@code previous} to this snapshot, skipping shared subtrees. */
        public List<ElementChange<T>> diff(SortedSetVersion<T> previous) {
            if (previous != null && previous.owner != this.owner) {
                throw new org.fluorine.ReactiveException(
                    "Versions can only be compared if they come from the same sorted set.");
            }
            BlockTree.Node<T> oldRoot = previous == null ? null : previous.root;
            List<ElementChange<T>> out = new ArrayList<>();
            BlockTree.diff(oldRoot, root, comparator, (a, b) -> true, d -> {
                if (d.kind() == ChangeKind.ADDED) {
                    out.add(new ElementChange<>(ChangeKind.ADDED, d.newItem()));
                } else if (d.kind() == ChangeKind.REMOVED) {
                    out.add(new ElementChange<>(ChangeKind.REMOVED, d.oldItem()));
                }
            });
            return out;
        }

        @Override
        public String toString() {
            return "SortedSetVersion" + items();
        }
    }

    private final Object stateLock = new Object();
    private BlockTree.Node<T> root;
    private final Comparator<? super T> comparator;
    private final Signal countSignal = new Signal();
    private final SignalMap<T> elementSignals;

    public ReactiveSortedSet() {
        this(null, null, null);
    }

    public ReactiveSortedSet(Collection<? extends T> initial) {
        this(initial, null, null);
    }

    public ReactiveSortedSet(Comparator<? super T> comparator) {
        this(null, null, comparator);
    }

    public ReactiveSortedSet(Collection<? extends T> initial, Comparator<? super T> comparator) {
        this(initial, null, comparator);
    }

    public ReactiveSortedSet(Collection<? extends T> initial, String name, Comparator<? super T> comparator) {
        super(buildInitial(initial, comparator), name, (a, b) -> a == b);
        peekValue().owner = this;
        this.comparator = comparator != null ? comparator : BlockTree::defaultCompare;
        this.root = peekValue().root;
        this.elementSignals = new SignalMap<>((a, b) -> this.comparator.compare(a, b) == 0);
    }

    private static <T> SortedSetVersion<T> buildInitial(
            Collection<? extends T> initial,
            Comparator<? super T> comparator) {
        Comparator<? super T> cmp = comparator != null ? comparator : BlockTree::defaultCompare;
        BlockTree.Node<T> r = null;
        if (initial != null) {
            for (T el : NonNull.elements(initial, "initial")) {
                r = BlockTree.add(r, el, cmp, false, null).root();
            }
        }
        return new SortedSetVersion<>(r, cmp);
    }

    public int size() {
        recordRead();
        synchronized (stateLock) {
            return BlockTree.count(root);
        }
    }

    public boolean isEmpty() {
        return size() == 0;
    }

    public boolean contains(T item) {
        NonNull.element(item);
        elementSignals.recordRead(item);
        synchronized (stateLock) {
            return BlockTree.find(root, item, comparator).found();
        }
    }

    public T atIndex(int index) {
        // Positional read depends on the full sorted structure.
        return value().atIndex(index);
    }

    public boolean add(T item) {
        NonNull.element(item);
        SortedSetVersion<T> next;
        synchronized (stateLock) {
            BlockTree.AddResult<T> res = BlockTree.add(root, item, comparator, false, null);
            if (!res.changed()) {
                return false;
            }
            root = res.root();
            next = own(new SortedSetVersion<>(root, comparator));
        }
        publishValue(next);
        countSignal.triggerReactions();
        elementSignals.trigger(item);
        return true;
    }

    public boolean remove(T item) {
        NonNull.element(item);
        SortedSetVersion<T> next;
        synchronized (stateLock) {
            BlockTree.RemoveResult<T> res = BlockTree.remove(root, item, comparator);
            if (!res.removed()) {
                return false;
            }
            root = res.root();
            next = own(new SortedSetVersion<>(root, comparator));
        }
        publishValue(next);
        countSignal.triggerReactions();
        elementSignals.trigger(item);
        return true;
    }

    public void addAll(Collection<? extends T> toAdd) {
        var checkedInput = NonNull.elements(toAdd, "toAdd");
        List<T> added = new ArrayList<>();
        SortedSetVersion<T> next;
        synchronized (stateLock) {
            BlockTree.Node<T> cur = root;
            for (T el : checkedInput) {
                BlockTree.AddResult<T> res = BlockTree.add(cur, el, comparator, false, null);
                if (res.changed()) {
                    cur = res.root();
                    added.add(el);
                }
            }
            if (added.isEmpty()) {
                return;
            }
            root = cur;
            next = own(new SortedSetVersion<>(root, comparator));
        }
        publishValue(next);
        countSignal.triggerReactions();
        for (T el : added) {
            elementSignals.trigger(el);
        }
    }

    public void clear() {
        List<T> removed = new ArrayList<>();
        SortedSetVersion<T> next;
        synchronized (stateLock) {
            if (root == null) {
                return;
            }
            BlockTree.iterate(root).forEach(removed::add);
            root = null;
            next = own(new SortedSetVersion<>(null, comparator));
        }
        publishValue(next);
        countSignal.triggerReactions();
        for (T el : removed) {
            elementSignals.trigger(el);
        }
    }

    public void replaceAll(Collection<? extends T> replacement) {
        var checkedInput = NonNull.elements(replacement, "replacement");
        List<T> flipped = new ArrayList<>();
        boolean countChanged;
        SortedSetVersion<T> next;
        synchronized (stateLock) {
            BlockTree.Node<T> newRoot = null;
            for (T el : checkedInput) {
                newRoot = BlockTree.add(newRoot, el, comparator, false, null).root();
            }
            BlockTree.diff(root, newRoot, comparator, (a, b) -> true, d -> {
                if (d.kind() == ChangeKind.ADDED) {
                    flipped.add(d.newItem());
                } else if (d.kind() == ChangeKind.REMOVED) {
                    flipped.add(d.oldItem());
                }
            });
            if (flipped.isEmpty()) {
                return;
            }
            countChanged = BlockTree.count(root) != BlockTree.count(newRoot);
            root = newRoot;
            next = own(new SortedSetVersion<>(root, comparator));
        }
        publishValue(next);
        if (countChanged) {
            countSignal.triggerReactions();
        }
        for (T el : flipped) {
            elementSignals.trigger(el);
        }
    }

    private SortedSetVersion<T> own(SortedSetVersion<T> picture) {
        picture.owner = this;
        return picture;
    }
}
