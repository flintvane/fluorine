package org.fluorine.collections;

import java.util.ArrayList;
import java.util.Collection;
import java.util.Collections;
import java.util.Iterator;
import java.util.List;
import java.util.Objects;
import java.util.function.BiPredicate;
import org.fluorine.ReactiveException;
import org.fluorine.Register;
import org.fluorine.Signal;
import org.fluorine.collections.CollectionChanges.ElementChange;

/**
 * A reactive set with immutable {@link SetVersion} snapshots and per-element / count subscriptions.
 * Does not accept {@code null} as an element.
 *
 * @param <T> element type
 */
public final class ReactiveSet<T> extends ReactiveCollection<ReactiveSet.SetVersion<T>> {

    /** Immutable snapshot of a {@link ReactiveSet}. */
    public static final class SetVersion<T> implements Iterable<T> {
        private Object owner;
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

        public List<ElementChange<T>> diff(SetVersion<T> previous) {
            if (previous != null && previous.owner != this.owner) {
                throw new org.fluorine.ReactiveException(
                    "Versions can only be compared if they come from the same set.");
            }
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

        @Override
        public String toString() {
            return "SetVersion" + items;
        }
    }

    private final Object stateLock = new Object();
    private final List<T> items = new ArrayList<>();
    private final BiPredicate<? super T, ? super T> equalsFn;
    private final Signal countSignal = new Signal();
    private final SignalMap<T> elementSignals;

    public ReactiveSet() {
        this(List.of(), null, null);
    }

    public ReactiveSet(Collection<? extends T> initial) {
        this(initial, null, null);
    }

    public ReactiveSet(Collection<? extends T> initial, BiPredicate<? super T, ? super T> equalsFn) {
        this(initial, null, equalsFn);
    }

    public ReactiveSet(Collection<? extends T> initial, String name, BiPredicate<? super T, ? super T> equalsFn) {
        super(new SetVersion<>(dedup(initial, equalsFn), equalsFn), name, (a, b) -> a == b);
        peekValue().owner = this;
        this.equalsFn = equalsFn;
        this.elementSignals = new SignalMap<>(equalsFn);
        this.items.addAll(peekValue().items());
    }

    private static <T> List<T> dedup(Collection<? extends T> src, BiPredicate<? super T, ? super T> eq) {
        List<T> out = new ArrayList<>();
        Objects.requireNonNull(src, "initial");
        for (T el : NonNull.elements(src, "initial")) {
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
        recordRead();
        synchronized (stateLock) {
            return items.size();
        }
    }

    public boolean isEmpty() {
        return size() == 0;
    }

    public boolean contains(T item) {
        NonNull.element(item);
        elementSignals.recordRead(item);
        synchronized (stateLock) {
            return indexOfLocked(item) >= 0;
        }
    }

    public boolean add(T item) {
        NonNull.element(item);
        SetVersion<T> next;
        synchronized (stateLock) {
            if (indexOfLocked(item) >= 0) {
                return false;
            }
            items.add(item);
            next = own(new SetVersion<>(items, equalsFn));
        }
        publishValue(next);
        countSignal.triggerReactions();
        elementSignals.trigger(item);
        return true;
    }

    public boolean remove(T item) {
        NonNull.element(item);
        SetVersion<T> next;
        synchronized (stateLock) {
            int idx = indexOfLocked(item);
            if (idx < 0) {
                return false;
            }
            items.remove(idx);
            next = own(new SetVersion<>(items, equalsFn));
        }
        publishValue(next);
        countSignal.triggerReactions();
        elementSignals.trigger(item);
        return true;
    }

    public void addAll(Collection<? extends T> toAdd) {
        var checkedInput = NonNull.elements(toAdd, "toAdd");
        List<T> added = new ArrayList<>();
        SetVersion<T> next;
        synchronized (stateLock) {
            for (T el : checkedInput) {
                if (indexOfLocked(el) < 0) {
                    items.add(el);
                    added.add(el);
                }
            }
            if (added.isEmpty()) {
                return;
            }
            next = own(new SetVersion<>(items, equalsFn));
        }
        publishValue(next);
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
            next = own(new SetVersion<>(List.of(), equalsFn));
        }
        publishValue(next);
        countSignal.triggerReactions();
        for (T el : removed) {
            elementSignals.trigger(el);
        }
    }

    public void replaceAll(Collection<? extends T> replacement) {
        var checkedInput = NonNull.elements(replacement, "replacement");
        List<T> nextItems = dedup(checkedInput, equalsFn);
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
            next = own(new SetVersion<>(items, equalsFn));
        }
        publishValue(next);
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

    /** Applies removed, then added, then updated changes as one net write. */
    public boolean apply(Collection<CollectionChanges.ElementChange<T>> changes) {
        var checkedInput = NonNull.elementChanges(changes);
        List<T> presence = new ArrayList<>();
        boolean changed = false;
        SetVersion<T> next;
        synchronized (stateLock) {
            List<T> nxt = new ArrayList<>(items);
            for (var ch : checkedInput) {
                if (ch.kind() == ChangeKind.REMOVED) {
                    int idx = indexIn(nxt, ch.element());
                    if (idx < 0) throw new ReactiveException("Apply cannot remove an element that is not in the set.");
                    nxt.remove(idx);
                }
            }
            for (var ch : checkedInput) {
                if (ch.kind() == ChangeKind.ADDED) {
                    if (indexIn(nxt, ch.element()) >= 0) throw new ReactiveException("Apply cannot add an element that is already in the set.");
                    nxt.add(ch.element());
                }
            }
            for (var ch : checkedInput) {
                if (ch.kind() == ChangeKind.UPDATED) {
                    int idx = indexIn(nxt, ch.element());
                    if (idx < 0) throw new ReactiveException("Apply cannot update an element that is not in the set.");
                    if (nxt.get(idx) != ch.element()) {
                        nxt.set(idx, ch.element());
                        changed = true;
                    }
                }
            }
            for (T o : items) if (indexIn(nxt, o) < 0) { presence.add(o); changed = true; }
            for (T n : nxt) if (indexIn(items, n) < 0) { presence.add(n); changed = true; }
            if (!changed) {
                for (int i = 0; i < nxt.size(); i++) {
                    if (i >= items.size() || items.get(i) != nxt.get(i)) { changed = true; break; }
                }
            }
            if (!changed) return false;
            items.clear();
            items.addAll(nxt);
            next = own(new SetVersion<>(items, equalsFn));
        }
        publishValue(next);
        for (T el : presence) elementSignals.trigger(el);
        return true;
    }

    private int indexIn(List<T> list, T item) {
        for (int i = 0; i < list.size(); i++) {
            if (SignalMap.same(list.get(i), item, equalsFn)) return i;
        }
        return -1;
    }

    private SetVersion<T> own(SetVersion<T> picture) {
        picture.owner = this;
        return picture;
    }
}
