package org.fluorine.collections;

import java.util.ArrayList;
import java.util.Collection;
import java.util.Collections;
import java.util.Iterator;
import java.util.List;
import java.util.function.BiPredicate;
import org.fluorine.Register;
import org.fluorine.Signal;
import org.fluorine.collections.CollectionChanges.IndexChange;

/**
 * A reactive list with immutable {@link ListVersion} snapshots, fine-grained index/count/element
 * subscriptions, and {@code diff(previous)}.
 *
 * @param <T> element type
 */
public final class ReactiveList<T> extends ReactiveCollection<ReactiveList.ListVersion<T>> implements Iterable<T> {

    /** Immutable snapshot of a {@link ReactiveList}. */
    public static final class ListVersion<T> implements Iterable<T> {
        private final List<T> items;
        private final BiPredicate<? super T, ? super T> equalsFn;

        ListVersion(List<T> items, BiPredicate<? super T, ? super T> equalsFn) {
            this.items = Collections.unmodifiableList(new ArrayList<>(items));
            this.equalsFn = equalsFn;
        }

        public List<T> items() {
            return items;
        }

        public int size() {
            return items.size();
        }

        public boolean isEmpty() {
            return items.isEmpty();
        }

        public T get(int index) {
            return items.get(index);
        }

        public boolean contains(T item) {
            NonNull.element(item);
            for (T el : items) {
                if (SignalMap.same(el, item, equalsFn)) {
                    return true;
                }
            }
            return false;
        }

        @Override
        public Iterator<T> iterator() {
            return items.iterator();
        }

        /** Computes index-by-index changes from {@code previous} to this version. */
        public List<IndexChange<T>> diff(ListVersion<T> previous) {
            List<IndexChange<T>> out = new ArrayList<>();
            List<T> oldItems = previous == null ? List.of() : previous.items;
            int minLen = Math.min(oldItems.size(), items.size());
            for (int i = 0; i < minLen; i++) {
                T o = oldItems.get(i);
                T n = items.get(i);
                if (!SignalMap.same(o, n, equalsFn)) {
                    out.add(new IndexChange<>(ChangeKind.UPDATED, i, o, n));
                }
            }
            for (int i = minLen; i < items.size(); i++) {
                out.add(new IndexChange<>(ChangeKind.ADDED, i, null, items.get(i)));
            }
            for (int i = minLen; i < oldItems.size(); i++) {
                out.add(new IndexChange<>(ChangeKind.REMOVED, i, oldItems.get(i), null));
            }
            return out;
        }

        @Override
        public String toString() {
            return "ListVersion" + items;
        }
    }

    private final Object stateLock = new Object();
    private final List<T> items = new ArrayList<>();
    private final BiPredicate<? super T, ? super T> equalsFn;
    private final Signal countSignal = new Signal();
    private final SignalMap<Integer> indexSignals = new SignalMap<>(null);
    private final SignalMap<T> elementSignals;

    public ReactiveList() {
        this(List.of(), null, null);
    }

    public ReactiveList(Collection<? extends T> initial) {
        this(initial, null, null);
    }

    public ReactiveList(Collection<? extends T> initial, BiPredicate<? super T, ? super T> equalsFn) {
        this(initial, null, equalsFn);
    }

    public ReactiveList(Collection<? extends T> initial, String name, BiPredicate<? super T, ? super T> equalsFn) {
        super(new ListVersion<>(NonNull.elements(initial, "initial"), equalsFn),
              name, (a, b) -> a == b);
        this.equalsFn = equalsFn;
        this.elementSignals = new SignalMap<>(equalsFn);
        this.items.addAll(peekValue().items());
    }

    /**
     * Returns the list size and subscribes to the whole list, so the reader reruns whenever
     * the list's picture changes (not only when the size changes).
     */
    public int size() {
        recordRead();
        synchronized (stateLock) {
            return items.size();
        }
    }

    /** Returns whether the list is empty and subscribes to count changes. */
    public boolean isEmpty() {
        return size() == 0;
    }

    /**
     * Returns the element at {@code index}.
     *
     * <p>A negative index throws {@link IndexOutOfBoundsException} without recording a dependency.
     * An index {@code >= size()} records that index (so a later write that fills it triggers the
     * reaction) and then throws {@link IndexOutOfBoundsException}.
     */
    public T get(int index) {
        if (index < 0) {
            throw new IndexOutOfBoundsException("Negative index: " + index);
        }
        indexSignals.recordRead(index);
        synchronized (stateLock) {
            if (index >= items.size()) {
                throw new IndexOutOfBoundsException("Index " + index + " out of bounds for size " + items.size());
            }
            return items.get(index);
        }
    }

    /**
     * Returns the index of the first occurrence of {@code item}, or {@code -1}.
     * Subscribes to the whole list, so any later change reruns the reader.
     */
    public int indexOf(T item) {
        NonNull.element(item);
        recordRead();
        synchronized (stateLock) {
            return indexOfLocked(item);
        }
    }

    /**
     * Walks a snapshot of the list and subscribes to the whole list, even when the walk
     * is empty or stops early.
     */
    @Override
    public Iterator<T> iterator() {
        recordRead();
        synchronized (stateLock) {
            return new ArrayList<>(items).iterator();
        }
    }

    /** Returns whether {@code item} is present and subscribes to its presence transitions. */
    public boolean contains(T item) {
        NonNull.element(item);
        elementSignals.recordRead(item);
        synchronized (stateLock) {
            return countOccurrencesLocked(item) > 0;
        }
    }

    /** Appends {@code item} to the end of the list. */
    public void add(T item) {
        NonNull.element(item);
        int idx;
        boolean presenceChanged;
        ListVersion<T> next;
        synchronized (stateLock) {
            presenceChanged = countOccurrencesLocked(item) == 0;
            idx = items.size();
            items.add(item);
            next = new ListVersion<>(items, equalsFn);
        }
        publishValue(next);
        countSignal.triggerReactions();
        indexSignals.trigger(idx);
        if (presenceChanged) {
            elementSignals.trigger(item);
        }
    }

    /** Inserts {@code item} at {@code index} (0..size). */
    public void insert(int index, T item) {
        NonNull.element(item);
        boolean presenceChanged;
        List<T> oldItems;
        ListVersion<T> next;
        synchronized (stateLock) {
            if (index < 0 || index > items.size()) {
                throw new IndexOutOfBoundsException("Index " + index + " out of bounds for size " + items.size());
            }
            oldItems = new ArrayList<>(items);
            presenceChanged = countOccurrencesLocked(item) == 0;
            items.add(index, item);
            next = new ListVersion<>(items, equalsFn);
        }
        publishValue(next);
        countSignal.triggerReactions();
        triggerShiftedIndexes(oldItems, next.items());
        if (presenceChanged) {
            elementSignals.trigger(item);
        }
    }

    /** Replaces the element at {@code index}. Returns {@code true} if the value changed. */
    public boolean set(int index, T item) {
        NonNull.element(item);
        T old;
        boolean oldGone;
        boolean newAdded;
        ListVersion<T> next;
        synchronized (stateLock) {
            if (index < 0 || index >= items.size()) {
                throw new IndexOutOfBoundsException("Index " + index + " out of bounds for size " + items.size());
            }
            old = items.get(index);
            if (SignalMap.same(old, item, equalsFn)) {
                return false;
            }
            boolean hadNew = countOccurrencesLocked(item) > 0;
            items.set(index, item);
            oldGone = countOccurrencesLocked(old) == 0;
            newAdded = !hadNew;
            next = new ListVersion<>(items, equalsFn);
        }
        publishValue(next);
        indexSignals.trigger(index);
        if (oldGone) {
            elementSignals.trigger(old);
        }
        if (newAdded) {
            elementSignals.trigger(item);
        }
        return true;
    }

    /** Removes and returns the element at {@code index}. */
    public T removeAt(int index) {
        T removed;
        boolean presenceChanged;
        List<T> oldItems;
        ListVersion<T> next;
        synchronized (stateLock) {
            if (index < 0 || index >= items.size()) {
                throw new IndexOutOfBoundsException("Index " + index + " out of bounds for size " + items.size());
            }
            oldItems = new ArrayList<>(items);
            removed = items.remove(index);
            presenceChanged = countOccurrencesLocked(removed) == 0;
            next = new ListVersion<>(items, equalsFn);
        }
        publishValue(next);
        countSignal.triggerReactions();
        triggerShiftedIndexes(oldItems, next.items());
        if (presenceChanged) {
            elementSignals.trigger(removed);
        }
        return removed;
    }

    /** Removes the first occurrence of {@code item}. Returns {@code true} if found and removed. */
    public boolean remove(T item) {
        NonNull.element(item);
        int idx;
        synchronized (stateLock) {
            idx = indexOfLocked(item);
            if (idx < 0) {
                return false;
            }
        }
        removeAt(idx);
        return true;
    }

    /** Appends all items in {@code toAdd}. */
    public void addAll(Collection<? extends T> toAdd) {
        var checkedInput = NonNull.elements(toAdd, "toAdd");
        if (toAdd.isEmpty()) {
            return;
        }
        int startIdx;
        int endIdx;
        List<T> newlyPresent = new ArrayList<>();
        ListVersion<T> next;
        synchronized (stateLock) {
            startIdx = items.size();
            for (T el : checkedInput) {
                if (countOccurrencesLocked(el) == 0) {
                    newlyPresent.add(el);
                }
                items.add(el);
            }
            endIdx = items.size();
            next = new ListVersion<>(items, equalsFn);
        }
        publishValue(next);
        countSignal.triggerReactions();
        for (int i = startIdx; i < endIdx; i++) {
            indexSignals.trigger(i);
        }
        for (T el : newlyPresent) {
            elementSignals.trigger(el);
        }
    }

    /** Removes all elements. */
    public void clear() {
        int oldSize;
        List<T> oldDistinct;
        ListVersion<T> next;
        synchronized (stateLock) {
            if (items.isEmpty()) {
                return;
            }
            oldSize = items.size();
            oldDistinct = distinctLocked(items);
            items.clear();
            next = new ListVersion<>(items, equalsFn);
        }
        publishValue(next);
        countSignal.triggerReactions();
        for (int i = 0; i < oldSize; i++) {
            indexSignals.trigger(i);
        }
        for (T el : oldDistinct) {
            elementSignals.trigger(el);
        }
    }

    /** Replaces the entire list contents in one update. */
    public void replaceAll(Collection<? extends T> replacement) {
        var checkedInput = NonNull.elements(replacement, "replacement");
        List<T> newList = new ArrayList<>(checkedInput);
        List<Integer> changedIndices = new ArrayList<>();
        List<T> presenceFlipped = new ArrayList<>();
        boolean countChanged;
        ListVersion<T> next;
        synchronized (stateLock) {
            List<T> oldCopy = new ArrayList<>(items);
            int maxLen = Math.max(oldCopy.size(), newList.size());
            boolean anyDiff = oldCopy.size() != newList.size();
            for (int i = 0; i < maxLen; i++) {
                if (i >= oldCopy.size() || i >= newList.size()
                        || !SignalMap.same(oldCopy.get(i), newList.get(i), equalsFn)) {
                    changedIndices.add(i);
                    anyDiff = true;
                }
            }
            if (!anyDiff) {
                return;
            }
            countChanged = oldCopy.size() != newList.size();
            List<T> oldDistinct = distinctLocked(oldCopy);
            List<T> newDistinct = distinctLocked(newList);
            for (T el : oldDistinct) {
                if (!containsInList(newDistinct, el)) {
                    presenceFlipped.add(el);
                }
            }
            for (T el : newDistinct) {
                if (!containsInList(oldDistinct, el)) {
                    presenceFlipped.add(el);
                }
            }
            items.clear();
            items.addAll(newList);
            next = new ListVersion<>(items, equalsFn);
        }
        publishValue(next);
        if (countChanged) {
            countSignal.triggerReactions();
        }
        for (int idx : changedIndices) {
            indexSignals.trigger(idx);
        }
        for (T el : presenceFlipped) {
            elementSignals.trigger(el);
        }
    }

    /**
     * Notifies watched indexes whose slot now holds a different value, or that gained or lost
     * a value. A shifted index whose value is unchanged is not notified.
     */
    private void triggerShiftedIndexes(List<T> oldItems, List<T> newItems) {
        for (Integer idx : indexSignals.keys()) {
            if (idx == null || idx < 0) {
                continue;
            }
            boolean oldHas = idx < oldItems.size();
            boolean newHas = idx < newItems.size();
            if (!oldHas && !newHas) {
                continue;
            }
            if (oldHas != newHas || !SignalMap.same(oldItems.get(idx), newItems.get(idx), equalsFn)) {
                indexSignals.trigger(idx);
            }
        }
    }

    private int indexOfLocked(T item) {
        for (int i = 0; i < items.size(); i++) {
            if (SignalMap.same(items.get(i), item, equalsFn)) {
                return i;
            }
        }
        return -1;
    }

    private int countOccurrencesLocked(T item) {
        int c = 0;
        for (T el : items) {
            if (SignalMap.same(el, item, equalsFn)) {
                c++;
            }
        }
        return c;
    }

    private List<T> distinctLocked(List<T> list) {
        List<T> out = new ArrayList<>();
        for (T el : list) {
            if (!containsInList(out, el)) {
                out.add(el);
            }
        }
        return out;
    }

    private boolean containsInList(List<T> list, T item) {
        for (T el : list) {
            if (SignalMap.same(el, item, equalsFn)) {
                return true;
            }
        }
        return false;
    }
}
