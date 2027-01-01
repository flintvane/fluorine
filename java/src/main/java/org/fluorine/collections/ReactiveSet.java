package org.fluorine.collections;

import java.util.ArrayList;
import java.util.Collection;
import java.util.Collections;
import java.util.Iterator;
import java.util.List;
import java.util.Objects;
import java.util.function.BiPredicate;
import org.fluorine.Register;
import org.fluorine.Signal;
import org.fluorine.collections.CollectionChanges.ElementChange;

/**
 * A reactive set with immutable {@link SetVersion} snapshots and per-element / count subscriptions.
 * Accepts {@code null} as an element.
 *
 * @param <T> element type
 */
public final class ReactiveSet<T> extends Register<ReactiveSet.SetVersion<T>> {

    /** Immutable snapshot of a {@link ReactiveSet}. */
    public static final class SetVersion<T> implements Iterable<T> {
        private final List<T> items;
        private final BiPredicate<? super T, ? super T> equalsFn;

        SetVersion(List<T> items, BiPredicate<? super T, ? super T> equalsFn) {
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

        public boolean contains(T item) {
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

        public List<ElementChange<T>> diff(SetVersion<T> previous) {
            List<ElementChange<T>> out = new ArrayList<>();
            List<T> oldItems = previous == null ? List.of() : previous.items;
            for (T o : oldItems) {
                if (!contains(o)) {
                    out.add(new ElementChange<>(ChangeKind.REMOVED, o));
                }
            }
            for (T n : items) {
                boolean wasInOld = false;
                for (T o : oldItems) {
                    if (SignalMap.same(o, n, equalsFn)) {
                        wasInOld = true;
                        break;
                    }
                }
                if (!wasInOld) {
                    out.add(new ElementChange<>(ChangeKind.ADDED, n));
                }
            }
            return out;
        }
    }

    private final Object stateLock = new Object();
    private final List<T> items = new ArrayList<>();
    private final BiPredicate<? super T, ? super T> equalsFn;
    private final Signal countSignal = new Signal();
    private final SignalMap<T> elementSignals;

    public ReactiveSet() {
        this(null, null, null);
    }

    public ReactiveSet(Collection<? extends T> initial) {
        this(initial, null, null);
    }

    public ReactiveSet(Collection<? extends T> initial, BiPredicate<? super T, ? super T> equalsFn) {
        this(initial, null, equalsFn);
    }

    public ReactiveSet(Collection<? extends T> initial, String name, BiPredicate<? super T, ? super T> equalsFn) {
        super(new SetVersion<>(dedup(initial, equalsFn), equalsFn), name, (a, b) -> a == b);
        this.equalsFn = equalsFn;
        this.elementSignals = new SignalMap<>(equalsFn);
        this.items.addAll(dedup(initial, equalsFn));
    }

    private static <T> List<T> dedup(Collection<? extends T> src, BiPredicate<? super T, ? super T> eq) {
        List<T> out = new ArrayList<>();
        if (src == null) {
            return out;
        }
        for (T el : src) {
            boolean dup = false;
            for (T existing : out) {
                if (SignalMap.same(existing, el, eq)) {
                    dup = true;
                    break;
                }
            }
            if (!dup) {
                out.add(el);
            }
        }
        return out;
    }

    public int size() {
        countSignal.recordRead();
        synchronized (stateLock) {
            return items.size();
        }
    }

    public boolean isEmpty() {
        return size() == 0;
    }

    public boolean contains(T item) {
        elementSignals.recordRead(item);
        synchronized (stateLock) {
            return indexOfLocked(item) >= 0;
        }
    }

    public boolean add(T item) {
        SetVersion<T> next;
        synchronized (stateLock) {
            if (indexOfLocked(item) >= 0) {
                return false;
            }
            items.add(item);
            next = new SetVersion<>(items, equalsFn);
        }
        setValue(next);
        countSignal.triggerReactions();
        elementSignals.trigger(item);
        return true;
    }

    public boolean remove(T item) {
        SetVersion<T> next;
        synchronized (stateLock) {
            int idx = indexOfLocked(item);
            if (idx < 0) {
                return false;
            }
            items.remove(idx);
            next = new SetVersion<>(items, equalsFn);
        }
        setValue(next);
        countSignal.triggerReactions();
        elementSignals.trigger(item);
        return true;
    }

    public void addAll(Collection<? extends T> toAdd) {
        Objects.requireNonNull(toAdd, "toAdd");
        List<T> added = new ArrayList<>();
        SetVersion<T> next;
        synchronized (stateLock) {
            for (T el : toAdd) {
                if (indexOfLocked(el) < 0) {
                    items.add(el);
                    added.add(el);
                }
            }
            if (added.isEmpty()) {
                return;
            }
            next = new SetVersion<>(items, equalsFn);
        }
        setValue(next);
        countSignal.triggerReactions();
        for (T el : added) {
            elementSignals.trigger(el);
        }
    }

    public void clear() {
        List<T> removed;
        SetVersion<T> next;
        synchronized (stateLock) {
            if (items.isEmpty()) {
                return;
            }
            removed = new ArrayList<>(items);
            items.clear();
            next = new SetVersion<>(List.of(), equalsFn);
        }
        setValue(next);
        countSignal.triggerReactions();
        for (T el : removed) {
            elementSignals.trigger(el);
        }
    }

    public void replaceAll(Collection<? extends T> replacement) {
        Objects.requireNonNull(replacement, "replacement");
        List<T> nextItems = dedup(replacement, equalsFn);
        List<T> flipped = new ArrayList<>();
        boolean countChanged;
        SetVersion<T> next;
        synchronized (stateLock) {
            for (T o : items) {
                if (!containsIn(nextItems, o)) {
                    flipped.add(o);
                }
            }
            for (T n : nextItems) {
                if (indexOfLocked(n) < 0) {
                    flipped.add(n);
                }
            }
            if (flipped.isEmpty()) {
                return;
            }
            countChanged = items.size() != nextItems.size();
            items.clear();
            items.addAll(nextItems);
            next = new SetVersion<>(items, equalsFn);
        }
        setValue(next);
        if (countChanged) {
            countSignal.triggerReactions();
        }
        for (T el : flipped) {
            elementSignals.trigger(el);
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

    private boolean containsIn(List<T> list, T item) {
        for (T el : list) {
            if (SignalMap.same(el, item, equalsFn)) {
                return true;
            }
        }
        return false;
    }
}
