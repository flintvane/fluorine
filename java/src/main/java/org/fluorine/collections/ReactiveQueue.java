package org.fluorine.collections;

import java.util.LinkedList;
import java.util.ArrayList;
import java.util.Collection;
import java.util.Collections;
import java.util.Deque;
import java.util.Iterator;
import java.util.List;
import java.util.NoSuchElementException;
import java.util.Optional;
import java.util.function.BiPredicate;
import org.fluorine.Register;
import org.fluorine.Signal;
import org.fluorine.collections.CollectionChanges.IndexChange;

/**
 * A reactive FIFO queue with immutable {@link QueueVersion} snapshots and fine-grained
 * head, count, and element-presence subscriptions.
 *
 * @param <T> element type
 */
public final class ReactiveQueue<T> extends ReactiveCollection<ReactiveQueue.QueueVersion<T>> {

    /** Immutable snapshot of a {@link ReactiveQueue} in front-to-back order. */
    public static final class QueueVersion<T> implements Iterable<T> {
        private final List<T> items;
        private final BiPredicate<? super T, ? super T> equalsFn;

        QueueVersion(List<T> items, BiPredicate<? super T, ? super T> equalsFn) {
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

        public T peek() {
            if (items.isEmpty()) {
                throw new NoSuchElementException("Queue is empty");
            }
            return items.get(0);
        }

        public Optional<T> tryPeek() {
            return items.isEmpty() ? Optional.empty() : Optional.of(items.get(0));
        }

        @Override
        public String toString() {
            return "QueueVersion" + items;
        }

        @Override
        public Iterator<T> iterator() {
            return items.iterator();
        }

        public List<IndexChange<T>> diff(QueueVersion<T> previous) {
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
    }

    private final Object stateLock = new Object();
    private final Deque<T> deque = new LinkedList<>();
    private final BiPredicate<? super T, ? super T> equalsFn;
    private final Signal countSignal = new Signal();
    private final Signal headSignal = new Signal();
    private final Signal tailSignal = new Signal();
    private final SignalMap<T> elementSignals;

    public ReactiveQueue() {
        this(List.of(), null, null);
    }

    public ReactiveQueue(Collection<? extends T> initial) {
        this(initial, null, null);
    }

    public ReactiveQueue(Collection<? extends T> initial, String name, BiPredicate<? super T, ? super T> equalsFn) {
        super(new QueueVersion<>(NonNull.elements(initial, "initial"), equalsFn),
              name, (a, b) -> a == b);
        this.equalsFn = equalsFn;
        this.elementSignals = new SignalMap<>(equalsFn);
        for (T el : peekValue().items()) {
            this.deque.addLast(el);
        }
    }

    public int size() {
        countSignal.recordRead();
        synchronized (stateLock) {
            return deque.size();
        }
    }

    public boolean isEmpty() {
        return size() == 0;
    }

    public T peek() {
        headSignal.recordRead();
        synchronized (stateLock) {
            if (deque.isEmpty()) {
                throw new NoSuchElementException("Queue is empty");
            }
            return deque.peekFirst();
        }
    }

    public Optional<T> tryPeek() {
        headSignal.recordRead();
        synchronized (stateLock) {
            if (deque.isEmpty()) {
                return Optional.empty();
            }
            return Optional.of(deque.peekFirst());
        }
    }

    public boolean contains(T item) {
        NonNull.element(item);
        elementSignals.recordRead(item);
        synchronized (stateLock) {
            return countOccurrencesLocked(item) > 0;
        }
    }

    public void enqueue(T item) {
        NonNull.element(item);
        boolean wasEmpty;
        boolean presenceChanged;
        QueueVersion<T> next;
        synchronized (stateLock) {
            wasEmpty = deque.isEmpty();
            presenceChanged = countOccurrencesLocked(item) == 0;
            deque.addLast(item);
            next = new QueueVersion<>(new ArrayList<>(deque), equalsFn);
        }
        publishValue(next);
        countSignal.triggerReactions();
        tailSignal.triggerReactions();
        if (wasEmpty) {
            headSignal.triggerReactions();
        }
        if (presenceChanged) {
            elementSignals.trigger(item);
        }
    }

    /** Adds {@code item} at the front. */
    public void pushFront(T item) {
        NonNull.element(item);
        boolean wasEmpty;
        boolean presenceChanged;
        QueueVersion<T> next;
        synchronized (stateLock) {
            wasEmpty = deque.isEmpty();
            presenceChanged = countOccurrencesLocked(item) == 0;
            deque.addFirst(item);
            next = new QueueVersion<>(new ArrayList<>(deque), equalsFn);
        }
        publishValue(next);
        countSignal.triggerReactions();
        headSignal.triggerReactions();
        if (wasEmpty) {
            tailSignal.triggerReactions();
        }
        if (presenceChanged) {
            elementSignals.trigger(item);
        }
    }

    /** Alias for {@link #enqueue(Object)}. */
    public void pushBack(T item) {
        NonNull.element(item);
        enqueue(item);
    }

    public void enqueueAll(Collection<? extends T> items) {
        var checkedInput = NonNull.elements(items, "items");
        if (items.isEmpty()) {
            return;
        }
        boolean wasEmpty;
        List<T> newlyPresent = new ArrayList<>();
        QueueVersion<T> next;
        synchronized (stateLock) {
            wasEmpty = deque.isEmpty();
            for (T el : checkedInput) {
                if (countOccurrencesLocked(el) == 0) {
                    newlyPresent.add(el);
                }
                deque.addLast(el);
            }
            next = new QueueVersion<>(new ArrayList<>(deque), equalsFn);
        }
        publishValue(next);
        countSignal.triggerReactions();
        tailSignal.triggerReactions();
        if (wasEmpty) {
            headSignal.triggerReactions();
        }
        for (T el : newlyPresent) {
            elementSignals.trigger(el);
        }
    }

    public T dequeue() {
        return popFront();
    }

    /** Removes and returns the front element. Subscribes the caller to the head. */
    public T popFront() {
        headSignal.recordRead();
        Pop<T> pop = popFrontLocked();
        if (!pop.taken()) {
            throw new NoSuchElementException("Queue is empty");
        }
        return pop.item();
    }

    /** Removes and returns the back element. Subscribes the caller to the tail. */
    public T popBack() {
        tailSignal.recordRead();
        Pop<T> pop = popBackLocked();
        if (!pop.taken()) {
            throw new NoSuchElementException("Queue is empty");
        }
        return pop.item();
    }

    public Optional<T> tryPopFront() {
        headSignal.recordRead();
        Pop<T> pop = popFrontLocked();
        return pop.taken() ? Optional.of(pop.item()) : Optional.empty();
    }

    public Optional<T> tryPopBack() {
        tailSignal.recordRead();
        Pop<T> pop = popBackLocked();
        return pop.taken() ? Optional.of(pop.item()) : Optional.empty();
    }

    private record Pop<T>(boolean taken, T item) {}

    /** Removes the front element if there is one, checking and removing under one lock. */
    private Pop<T> popFrontLocked() {
        T removed;
        boolean becameEmpty;
        boolean presenceChanged;
        QueueVersion<T> next;
        synchronized (stateLock) {
            if (deque.isEmpty()) {
                return new Pop<>(false, null);
            }
            removed = deque.removeFirst();
            becameEmpty = deque.isEmpty();
            presenceChanged = countOccurrencesLocked(removed) == 0;
            next = new QueueVersion<>(new ArrayList<>(deque), equalsFn);
        }
        publishValue(next);
        countSignal.triggerReactions();
        headSignal.triggerReactions();
        if (becameEmpty) {
            tailSignal.triggerReactions();
        }
        if (presenceChanged) {
            elementSignals.trigger(removed);
        }
        return new Pop<>(true, removed);
    }

    /** Removes the back element if there is one, checking and removing under one lock. */
    private Pop<T> popBackLocked() {
        T removed;
        boolean becameEmpty;
        boolean presenceChanged;
        QueueVersion<T> next;
        synchronized (stateLock) {
            if (deque.isEmpty()) {
                return new Pop<>(false, null);
            }
            removed = deque.removeLast();
            becameEmpty = deque.isEmpty();
            presenceChanged = countOccurrencesLocked(removed) == 0;
            next = new QueueVersion<>(new ArrayList<>(deque), equalsFn);
        }
        publishValue(next);
        countSignal.triggerReactions();
        tailSignal.triggerReactions();
        if (becameEmpty) {
            headSignal.triggerReactions();
        }
        if (presenceChanged) {
            elementSignals.trigger(removed);
        }
        return new Pop<>(true, removed);
    }

    public T peekBack() {
        tailSignal.recordRead();
        synchronized (stateLock) {
            if (deque.isEmpty()) {
                throw new NoSuchElementException("Queue is empty");
            }
            return deque.peekLast();
        }
    }

    public Optional<T> tryDequeue() {
        return tryPopFront();
    }

    public void clear() {
        List<T> oldDistinct = new ArrayList<>();
        QueueVersion<T> next;
        synchronized (stateLock) {
            if (deque.isEmpty()) {
                return;
            }
            for (T el : deque) {
                boolean seen = false;
                for (T u : oldDistinct) {
                    if (SignalMap.same(u, el, equalsFn)) {
                        seen = true;
                        break;
                    }
                }
                if (!seen) {
                    oldDistinct.add(el);
                }
            }
            deque.clear();
            next = new QueueVersion<>(List.of(), equalsFn);
        }
        publishValue(next);
        countSignal.triggerReactions();
        headSignal.triggerReactions();
        tailSignal.triggerReactions();
        for (T el : oldDistinct) {
            elementSignals.trigger(el);
        }
    }

    private int countOccurrencesLocked(T item) {
        int c = 0;
        for (T el : deque) {
            if (SignalMap.same(el, item, equalsFn)) {
                c++;
            }
        }
        return c;
    }
}
