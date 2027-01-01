package org.fluorine.collections;

import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.Iterator;
import java.util.List;
import java.util.Objects;
import java.util.function.BiPredicate;
import org.fluorine.Register;
import org.fluorine.Signal;
import org.fluorine.collections.CollectionChanges.IndexChange;

/**
 * A fixed-length reactive array with per-index subscriptions and immutable {@link ArrayVersion} snapshots.
 *
 * @param <T> element type
 */
public final class ReactiveArray<T> extends ReactiveCollection<ReactiveArray.ArrayVersion<T>> implements Iterable<T> {

    /** Immutable snapshot of a {@link ReactiveArray}. */
    public static final class ArrayVersion<T> implements Iterable<T> {
        private final List<T> items;
        private final BiPredicate<? super T, ? super T> equalsFn;

        ArrayVersion(List<T> items, BiPredicate<? super T, ? super T> equalsFn) {
            this.items = Collections.unmodifiableList(new ArrayList<>(items));
            this.equalsFn = equalsFn;
        }

        public List<T> items() {
            return items;
        }

        public int length() {
            return items.size();
        }

        public T get(int index) {
            return items.get(index);
        }

        @Override
        public Iterator<T> iterator() {
            return items.iterator();
        }

        public List<IndexChange<T>> diff(ArrayVersion<T> previous) {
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
            return "ArrayVersion" + items;
        }
    }

    private final Object stateLock = new Object();
    private final Object[] data;
    private final Signal[] indexSignals;
    private final BiPredicate<? super T, ? super T> equalsFn;

    /**
     * Creates an empty array; only a {@code length} of zero is accepted because arrays cannot hold {@code null}.
     * Use {@link #ReactiveArray(int, Object)} to create a non-empty array with an initial value.
     *
     * @throws NullPointerException if {@code length} is greater than zero
     * @throws IllegalArgumentException if {@code length} is negative
     */
    public ReactiveArray(int length) {
        this(length, null, null, null, false);
    }

    public ReactiveArray(int length, T fillValue) {
        this(length, fillValue, null, null);
    }

    public ReactiveArray(int length, T fillValue, String name, BiPredicate<? super T, ? super T> equalsFn) {
        this(length, fillValue, name, equalsFn, true);
    }

    private ReactiveArray(int length, T fillValue, String name, BiPredicate<? super T, ? super T> equalsFn, boolean explicitFill) {
        super(new ArrayVersion<>(createFilled(length, fillValue, explicitFill), equalsFn), name, (a, b) -> a == b);
        if (length < 0) {
            throw new IllegalArgumentException("length must be non-negative");
        }
        this.equalsFn = equalsFn;
        this.data = new Object[length];
        Arrays.fill(this.data, fillValue);
        this.indexSignals = new Signal[length];
        for (int i = 0; i < length; i++) {
            this.indexSignals[i] = new Signal();
        }
    }

    public ReactiveArray(List<? extends T> initial) {
        this(initial, null, null);
    }

    public ReactiveArray(List<? extends T> initial, String name, BiPredicate<? super T, ? super T> equalsFn) {
        super(new ArrayVersion<>(NonNull.elements(initial, "initial"), equalsFn),
              name, (a, b) -> a == b);
        this.equalsFn = equalsFn;
        this.data = peekValue().items().toArray();
        this.indexSignals = new Signal[this.data.length];
        for (int i = 0; i < this.data.length; i++) {
            this.indexSignals[i] = new Signal();
        }
    }

    private static <T> List<T> createFilled(int length, T fillValue, boolean explicitFill) {
        if (length < 0) {
            throw new IllegalArgumentException("length must be non-negative");
        }
        if (explicitFill) {
            NonNull.element(fillValue);
        } else if (length > 0) {
            Objects.requireNonNull(fillValue, "Reactive collections do not allow null elements; provide a non-null fill value or an initial list.");
        }
        List<T> list = new ArrayList<>(length);
        for (int i = 0; i < length; i++) {
            list.add(fillValue);
        }
        return list;
    }

    public int length() {
        return data.length;
    }

    /** Walks a snapshot and subscribes to the whole array, even when the walk stops early. */
    @Override
    public Iterator<T> iterator() {
        recordRead();
        return value().iterator();
    }

    @SuppressWarnings("unchecked")
    public T get(int index) {
        if (index < 0 || index >= data.length) {
            throw new IndexOutOfBoundsException("Index " + index + " out of bounds for length " + data.length);
        }
        indexSignals[index].recordRead();
        synchronized (stateLock) {
            return (T) data[index];
        }
    }

    @SuppressWarnings("unchecked")
    public boolean set(int index, T item) {
        NonNull.element(item);
        if (index < 0 || index >= data.length) {
            throw new IndexOutOfBoundsException("Index " + index + " out of bounds for length " + data.length);
        }
        ArrayVersion<T> next;
        synchronized (stateLock) {
            T old = (T) data[index];
            if (SignalMap.same(old, item, equalsFn)) {
                return false;
            }
            data[index] = item;
            next = snapshotLocked();
        }
        publishValue(next);
        indexSignals[index].triggerReactions();
        return true;
    }

    @SuppressWarnings("unchecked")
    public void fill(T item) {
        NonNull.element(item);
        List<Integer> changed = new ArrayList<>();
        ArrayVersion<T> next;
        synchronized (stateLock) {
            for (int i = 0; i < data.length; i++) {
                if (!SignalMap.same((T) data[i], item, equalsFn)) {
                    data[i] = item;
                    changed.add(i);
                }
            }
            if (changed.isEmpty()) {
                return;
            }
            next = snapshotLocked();
        }
        publishValue(next);
        for (int i : changed) {
            indexSignals[i].triggerReactions();
        }
    }

    @SuppressWarnings("unchecked")
    private ArrayVersion<T> snapshotLocked() {
        List<T> list = new ArrayList<>(data.length);
        for (Object o : data) {
            list.add((T) o);
        }
        return new ArrayVersion<>(list, equalsFn);
    }
}
