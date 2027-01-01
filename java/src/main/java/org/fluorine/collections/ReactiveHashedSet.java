package org.fluorine.collections;

import java.util.ArrayList;
import java.util.Collection;
import java.util.Collections;
import java.util.Iterator;
import java.util.List;
import java.util.Objects;
import java.util.function.BiPredicate;
import java.util.function.Function;
import java.util.function.ToIntFunction;
import org.fluorine.Register;
import org.fluorine.Signal;
import org.fluorine.collections.CollectionChanges.ElementChange;

/**
 * A reactive set backed by a persistent 32-way {@link HashTrie} with structural sharing
 * and subtree-skipping {@code diff(previous)}.
 *
 * @param <T> element type
 */
public final class ReactiveHashedSet<T> extends ReactiveCollection<ReactiveHashedSet.HashedSetVersion<T>> {

    /** Immutable snapshot of a {@link ReactiveHashedSet}. */
    public static final class HashedSetVersion<T> implements Iterable<T> {
        private Object owner;
        final HashTrie.Node<T> root;
        private final ToIntFunction<? super T> hashFn;
        private final BiPredicate<? super T, ? super T> equalsFn;

        HashedSetVersion(
                HashTrie.Node<T> root,
                ToIntFunction<? super T> hashFn,
                BiPredicate<? super T, ? super T> equalsFn) {
            this.root = root;
            this.hashFn = hashFn;
            this.equalsFn = equalsFn;
        }

        public int size() {
            return HashTrie.count(root);
        }

        public boolean isEmpty() {
            return root == null;
        }

        public boolean contains(T item) {
            NonNull.element(item);
            return HashTrie.find(root, item, hashFn, Function.identity(), equalsFn).found();
        }

        public List<T> items() {
            List<T> out = new ArrayList<>(size());
            HashTrie.iterate(root).forEach(out::add);
            return Collections.unmodifiableList(out);
        }

        @Override
        public Iterator<T> iterator() {
            return HashTrie.iterate(root).iterator();
        }

        public List<ElementChange<T>> diff(HashedSetVersion<T> previous) {
            if (previous != null && previous.owner != this.owner) {
                throw new org.fluorine.ReactiveException(
                    "Versions can only be compared if they come from the same hashed set.");
            }
            HashTrie.Node<T> oldRoot = previous == null ? null : previous.root;
            List<ElementChange<T>> out = new ArrayList<>();
            HashTrie.diff(oldRoot, root, Function.identity(), equalsFn, (a, b) -> true, d -> {
                if (d.kind() == ChangeKind.ADDED) {
                    out.add(new ElementChange<>(ChangeKind.ADDED, d.newEntry()));
                } else if (d.kind() == ChangeKind.REMOVED) {
                    out.add(new ElementChange<>(ChangeKind.REMOVED, d.oldEntry()));
                }
            });
            return out;
        }

        @Override
        public String toString() {
            return "HashedSetVersion" + items();
        }
    }

    private final Object stateLock = new Object();
    private HashTrie.Node<T> root;
    private final ToIntFunction<? super T> hashFn;
    private final BiPredicate<? super T, ? super T> equalsFn;
    private final Signal countSignal = new Signal();
    private final SignalMap<T> elementSignals;

    public ReactiveHashedSet() {
        this(null, null, null, null);
    }

    public ReactiveHashedSet(Collection<? extends T> initial) {
        this(initial, null, null, null);
    }

    public ReactiveHashedSet(
            Collection<? extends T> initial,
            ToIntFunction<? super T> hashFn,
            BiPredicate<? super T, ? super T> equalsFn) {
        this(initial, null, hashFn, equalsFn);
    }

    public ReactiveHashedSet(
            Collection<? extends T> initial,
            String name,
            ToIntFunction<? super T> hashFn,
            BiPredicate<? super T, ? super T> equalsFn) {
        super(buildInitial(initial, hashFn, equalsFn), name, (a, b) -> a == b);
        peekValue().owner = this;
        this.hashFn = hashFn != null ? hashFn : HashTrie::defaultHash;
        this.equalsFn = equalsFn != null ? equalsFn : Objects::equals;
        this.root = peekValue().root;
        this.elementSignals = new SignalMap<>(equalsFn);
    }

    private static <T> HashedSetVersion<T> buildInitial(
            Collection<? extends T> initial,
            ToIntFunction<? super T> hashFn,
            BiPredicate<? super T, ? super T> equalsFn) {
        ToIntFunction<? super T> hf = hashFn != null ? hashFn : HashTrie::defaultHash;
        BiPredicate<? super T, ? super T> ef = equalsFn != null ? equalsFn : Objects::equals;
        HashTrie.Node<T> r = null;
        if (initial != null) {
            for (T el : NonNull.elements(initial, "initial")) {
                r = HashTrie.add(r, el, hf, Function.identity(), ef, false, null).root();
            }
        }
        return new HashedSetVersion<>(r, hf, ef);
    }

    public int size() {
        recordRead();
        synchronized (stateLock) {
            return HashTrie.count(root);
        }
    }

    public boolean isEmpty() {
        return size() == 0;
    }

    public boolean contains(T item) {
        NonNull.element(item);
        elementSignals.recordRead(item);
        synchronized (stateLock) {
            return HashTrie.find(root, item, hashFn, Function.identity(), equalsFn).found();
        }
    }

    public boolean add(T item) {
        NonNull.element(item);
        HashedSetVersion<T> next;
        synchronized (stateLock) {
            var res = HashTrie.add(root, item, hashFn, Function.identity(), equalsFn, false, null);
            if (!res.changed()) {
                return false;
            }
            root = res.root();
            next = own(new HashedSetVersion<>(root, hashFn, equalsFn));
        }
        publishValue(next);
        countSignal.triggerReactions();
        elementSignals.trigger(item);
        return true;
    }

    public boolean remove(T item) {
        NonNull.element(item);
        HashedSetVersion<T> next;
        synchronized (stateLock) {
            var res = HashTrie.remove(root, item, hashFn, Function.identity(), equalsFn);
            if (!res.removed()) {
                return false;
            }
            root = res.root();
            next = own(new HashedSetVersion<>(root, hashFn, equalsFn));
        }
        publishValue(next);
        countSignal.triggerReactions();
        elementSignals.trigger(item);
        return true;
    }

    public void addAll(Collection<? extends T> toAdd) {
        var checkedInput = NonNull.elements(toAdd, "toAdd");
        List<T> added = new ArrayList<>();
        HashedSetVersion<T> next;
        synchronized (stateLock) {
            HashTrie.Node<T> cur = root;
            for (T el : checkedInput) {
                var res = HashTrie.add(cur, el, hashFn, Function.identity(), equalsFn, false, null);
                if (res.changed()) {
                    cur = res.root();
                    added.add(el);
                }
            }
            if (added.isEmpty()) {
                return;
            }
            root = cur;
            next = own(new HashedSetVersion<>(root, hashFn, equalsFn));
        }
        publishValue(next);
        countSignal.triggerReactions();
        for (T el : added) {
            elementSignals.trigger(el);
        }
    }

    public void clear() {
        List<T> removed = new ArrayList<>();
        HashedSetVersion<T> next;
        synchronized (stateLock) {
            if (root == null) {
                return;
            }
            HashTrie.iterate(root).forEach(removed::add);
            root = null;
            next = own(new HashedSetVersion<>(null, hashFn, equalsFn));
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
        HashedSetVersion<T> next;
        synchronized (stateLock) {
            HashTrie.Node<T> newRoot = null;
            for (T el : checkedInput) {
                newRoot = HashTrie.add(newRoot, el, hashFn, Function.identity(), equalsFn, false, null).root();
            }
            HashTrie.diff(root, newRoot, Function.identity(), equalsFn, (a, b) -> true, d -> {
                if (d.kind() == ChangeKind.ADDED) {
                    flipped.add(d.newEntry());
                } else if (d.kind() == ChangeKind.REMOVED) {
                    flipped.add(d.oldEntry());
                }
            });
            if (flipped.isEmpty()) {
                return;
            }
            countChanged = HashTrie.count(root) != HashTrie.count(newRoot);
            root = newRoot;
            next = own(new HashedSetVersion<>(root, hashFn, equalsFn));
        }
        publishValue(next);
        if (countChanged) {
            countSignal.triggerReactions();
        }
        for (T el : flipped) {
            elementSignals.trigger(el);
        }
    }

    private HashedSetVersion<T> own(HashedSetVersion<T> picture) {
        picture.owner = this;
        return picture;
    }
}
