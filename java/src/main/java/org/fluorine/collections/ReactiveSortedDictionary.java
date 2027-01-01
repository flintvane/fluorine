package org.fluorine.collections;

import java.util.ArrayList;
import java.util.Collections;
import java.util.Comparator;
import java.util.Iterator;
import java.util.List;
import java.util.Map;
import java.util.NoSuchElementException;
import java.util.Optional;
import java.util.function.BiPredicate;
import org.fluorine.Register;
import org.fluorine.Signal;
import org.fluorine.collections.CollectionChanges.EntryChange;
import org.fluorine.collections.CollectionChanges.KeyValue;

/**
 * A reactive sorted dictionary backed by a persistent {@link BlockTree} with structural sharing
 * and O(changed) subtree-skipping {@code diff(previous)}.
 *
 * @param <K> key type
 * @param <V> value type
 */
public final class ReactiveSortedDictionary<K, V>
        extends ReactiveCollection<ReactiveSortedDictionary.SortedDictionaryVersion<K, V>> {

    /** Immutable snapshot of a {@link ReactiveSortedDictionary}. */
    public static final class SortedDictionaryVersion<K, V> implements Iterable<KeyValue<K, V>> {
        private Object owner;
        final BlockTree.Node<KeyValue<K, V>> root;
        private final Comparator<KeyValue<K, V>> entryComparator;
        private final BiPredicate<? super V, ? super V> valueEquals;

        SortedDictionaryVersion(
                BlockTree.Node<KeyValue<K, V>> root,
                Comparator<KeyValue<K, V>> entryComparator,
                BiPredicate<? super V, ? super V> valueEquals) {
            this.root = root;
            this.entryComparator = entryComparator;
            this.valueEquals = valueEquals;
        }

        public int size() {
            return BlockTree.count(root);
        }

        public boolean isEmpty() {
            return root == null;
        }

        public boolean containsKey(K key) {
            NonNull.key(key);
            return BlockTree.find(root, new KeyValue<>(key, null), entryComparator).found();
        }

        public V get(K key) {
            NonNull.key(key);
            var res = BlockTree.find(root, new KeyValue<>(key, null), entryComparator);
            if (!res.found()) {
                throw new NoSuchElementException("Key not found: " + key);
            }
            return res.item().value();
        }

        public Optional<V> tryGet(K key) {
            NonNull.key(key);
            var res = BlockTree.find(root, new KeyValue<>(key, null), entryComparator);
            return res.found() ? Optional.of(res.item().value()) : Optional.empty();
        }

        public KeyValue<K, V> atIndex(int index) {
            return BlockTree.atIndex(root, index);
        }

        public List<KeyValue<K, V>> entries() {
            List<KeyValue<K, V>> out = new ArrayList<>(size());
            BlockTree.iterate(root).forEach(out::add);
            return Collections.unmodifiableList(out);
        }

        public List<K> keys() {
            List<K> out = new ArrayList<>(size());
            for (KeyValue<K, V> kv : BlockTree.iterate(root)) {
                out.add(kv.key());
            }
            return Collections.unmodifiableList(out);
        }

        @Override
        public Iterator<KeyValue<K, V>> iterator() {
            return BlockTree.iterate(root).iterator();
        }

        public List<EntryChange<K, V>> diff(SortedDictionaryVersion<K, V> previous) {
            if (previous != null && previous.owner != this.owner) {
                throw new org.fluorine.ReactiveException(
                    "Versions can only be compared if they come from the same sorted dictionary.");
            }
            BlockTree.Node<KeyValue<K, V>> oldRoot = previous == null ? null : previous.root;
            List<EntryChange<K, V>> out = new ArrayList<>();
            BlockTree.diff(
                    oldRoot,
                    root,
                    entryComparator,
                    (a, b) -> SignalMap.same(a.value(), b.value(), valueEquals),
                    d -> {
                        switch (d.kind()) {
                            case ADDED -> out.add(new EntryChange<>(
                                    ChangeKind.ADDED, d.newItem().key(), null, d.newItem().value()));
                            case REMOVED -> out.add(new EntryChange<>(
                                    ChangeKind.REMOVED, d.oldItem().key(), d.oldItem().value(), null));
                            case UPDATED -> out.add(new EntryChange<>(
                                    ChangeKind.UPDATED, d.newItem().key(), d.oldItem().value(), d.newItem().value()));
                        }
                    });
            return out;
        }

        @Override
        public String toString() {
            return "SortedDictionaryVersion" + entries();
        }
    }

    private final Object stateLock = new Object();
    private BlockTree.Node<KeyValue<K, V>> root;
    private final Comparator<? super K> keyComparator;
    private final Comparator<KeyValue<K, V>> entryComparator;
    private final BiPredicate<? super V, ? super V> valueEquals;
    private final Signal countSignal = new Signal();
    private final SignalMap<K> keySignals;
    private final SignalMap<K> presenceSignals;

    public ReactiveSortedDictionary() {
        this(null, null, null, null);
    }

    public ReactiveSortedDictionary(Map<? extends K, ? extends V> initial) {
        this(initial, null, null, null);
    }

    public ReactiveSortedDictionary(Comparator<? super K> keyComparator) {
        this(null, null, keyComparator, null);
    }

    public ReactiveSortedDictionary(
            Map<? extends K, ? extends V> initial,
            Comparator<? super K> keyComparator,
            BiPredicate<? super V, ? super V> valueEquals) {
        this(initial, null, keyComparator, valueEquals);
    }

    public ReactiveSortedDictionary(
            Map<? extends K, ? extends V> initial,
            String name,
            Comparator<? super K> keyComparator,
            BiPredicate<? super V, ? super V> valueEquals) {
        super(buildInitial(initial, keyComparator, valueEquals), name, (a, b) -> a == b);
        peekValue().owner = this;
        this.keyComparator = keyComparator != null ? keyComparator : BlockTree::defaultCompare;
        this.entryComparator = (a, b) -> this.keyComparator.compare(a.key(), b.key());
        this.valueEquals = valueEquals;
        this.root = peekValue().root;
        this.keySignals = new SignalMap<>((a, b) -> this.keyComparator.compare(a, b) == 0);
        this.presenceSignals = new SignalMap<>((a, b) -> this.keyComparator.compare(a, b) == 0);
    }

    private static <K, V> SortedDictionaryVersion<K, V> buildInitial(
            Map<? extends K, ? extends V> initial,
            Comparator<? super K> keyComparator,
            BiPredicate<? super V, ? super V> valueEquals) {
        Comparator<? super K> kc = keyComparator != null ? keyComparator : BlockTree::defaultCompare;
        Comparator<KeyValue<K, V>> ec = (a, b) -> kc.compare(a.key(), b.key());
        BlockTree.Node<KeyValue<K, V>> r = null;
        if (initial != null) {
            for (Map.Entry<? extends K, ? extends V> e : NonNull.map(initial, "initial")) {
                r = BlockTree.add(r, new KeyValue<>(e.getKey(), e.getValue()), ec, true, null).root();
            }
        }
        return new SortedDictionaryVersion<>(r, ec, valueEquals);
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

    /** Returns whether {@code key} is present. Subscribes to presence only: replacing the value does not rerun the reader. */
    public boolean containsKey(K key) {
        NonNull.key(key);
        presenceSignals.recordRead(key);
        synchronized (stateLock) {
            return BlockTree.find(root, new KeyValue<>(key, null), entryComparator).found();
        }
    }

    public V get(K key) {
        NonNull.key(key);
        keySignals.recordRead(key);
        synchronized (stateLock) {
            var res = BlockTree.find(root, new KeyValue<>(key, null), entryComparator);
            if (!res.found()) {
                throw new NoSuchElementException("Key not found: " + key);
            }
            return res.item().value();
        }
    }

    public Optional<V> tryGet(K key) {
        NonNull.key(key);
        keySignals.recordRead(key);
        synchronized (stateLock) {
            var res = BlockTree.find(root, new KeyValue<>(key, null), entryComparator);
            return res.found() ? Optional.of(res.item().value()) : Optional.empty();
        }
    }

    public V getOrDefault(K key, V defaultValue) {
        NonNull.key(key);
        keySignals.recordRead(key);
        synchronized (stateLock) {
            var res = BlockTree.find(root, new KeyValue<>(key, null), entryComparator);
            return res.found() ? res.item().value() : defaultValue;
        }
    }

    public boolean set(K key, V value) {
        NonNull.key(key);
        NonNull.value(value);
        boolean isNew;
        SortedDictionaryVersion<K, V> next;
        synchronized (stateLock) {
            var res = BlockTree.add(
                    root,
                    new KeyValue<>(key, value),
                    entryComparator,
                    true,
                    (a, b) -> SignalMap.same(a.value(), b.value(), valueEquals));
            if (!res.changed()) {
                return false;
            }
            isNew = !res.replaced();
            root = res.root();
            next = own(new SortedDictionaryVersion<>(root, entryComparator, valueEquals));
        }
        publishValue(next);
        if (isNew) {
            countSignal.triggerReactions();
            presenceSignals.trigger(key);
        }
        keySignals.trigger(key);
        return true;
    }

    public boolean put(K key, V value) {
        NonNull.key(key);
        NonNull.value(value);
        return set(key, value);
    }

    public boolean remove(K key) {
        NonNull.key(key);
        SortedDictionaryVersion<K, V> next;
        synchronized (stateLock) {
            var res = BlockTree.remove(root, new KeyValue<>(key, null), entryComparator);
            if (!res.removed()) {
                return false;
            }
            root = res.root();
            next = own(new SortedDictionaryVersion<>(root, entryComparator, valueEquals));
        }
        publishValue(next);
        countSignal.triggerReactions();
        presenceSignals.trigger(key);
        keySignals.trigger(key);
        return true;
    }

    public void putAll(Map<? extends K, ? extends V> toAdd) {
        var checkedInput = NonNull.map(toAdd, "toAdd");
        List<K> changed = new ArrayList<>();
        List<K> added = new ArrayList<>();
        boolean countChanged = false;
        SortedDictionaryVersion<K, V> next;
        synchronized (stateLock) {
            BlockTree.Node<KeyValue<K, V>> cur = root;
            for (Map.Entry<? extends K, ? extends V> e : checkedInput) {
                var res = BlockTree.add(
                        cur,
                        new KeyValue<>(e.getKey(), e.getValue()),
                        entryComparator,
                        true,
                        (a, b) -> SignalMap.same(a.value(), b.value(), valueEquals));
                if (res.changed()) {
                    cur = res.root();
                    changed.add(e.getKey());
                    if (!res.replaced()) {
                        countChanged = true;
                        added.add(e.getKey());
                    }
                }
            }
            if (changed.isEmpty()) {
                return;
            }
            root = cur;
            next = own(new SortedDictionaryVersion<>(root, entryComparator, valueEquals));
        }
        publishValue(next);
        if (countChanged) {
            countSignal.triggerReactions();
        }
        for (K k : changed) {
            keySignals.trigger(k);
        }
        for (K k : added) {
            presenceSignals.trigger(k);
        }
    }

    public void clear() {
        List<K> removedKeys = new ArrayList<>();
        SortedDictionaryVersion<K, V> next;
        synchronized (stateLock) {
            if (root == null) {
                return;
            }
            for (KeyValue<K, V> kv : BlockTree.iterate(root)) {
                removedKeys.add(kv.key());
            }
            root = null;
            next = own(new SortedDictionaryVersion<>(null, entryComparator, valueEquals));
        }
        publishValue(next);
        countSignal.triggerReactions();
        for (K k : removedKeys) {
            keySignals.trigger(k);
            presenceSignals.trigger(k);
        }
    }

    public void replaceAll(Map<? extends K, ? extends V> replacement) {
        var checkedInput = NonNull.map(replacement, "replacement");
        List<K> changed = new ArrayList<>();
        List<K> presenceChanged = new ArrayList<>();
        boolean countChanged;
        SortedDictionaryVersion<K, V> next;
        synchronized (stateLock) {
            BlockTree.Node<KeyValue<K, V>> newRoot = null;
            for (Map.Entry<? extends K, ? extends V> e : checkedInput) {
                newRoot = BlockTree.add(newRoot, new KeyValue<>(e.getKey(), e.getValue()), entryComparator, true, null).root();
            }
            BlockTree.diff(
                    root,
                    newRoot,
                    entryComparator,
                    (a, b) -> SignalMap.same(a.value(), b.value(), valueEquals),
                    d -> {
                        changed.add(d.newItem() != null ? d.newItem().key() : d.oldItem().key());
                        if (d.kind() != ChangeKind.UPDATED) {
                            presenceChanged.add(d.newItem() != null ? d.newItem().key() : d.oldItem().key());
                        }
                    });
            if (changed.isEmpty()) {
                return;
            }
            countChanged = BlockTree.count(root) != BlockTree.count(newRoot);
            root = newRoot;
            next = own(new SortedDictionaryVersion<>(root, entryComparator, valueEquals));
        }
        publishValue(next);
        if (countChanged) {
            countSignal.triggerReactions();
        }
        for (K k : changed) {
            keySignals.trigger(k);
        }
        for (K k : presenceChanged) {
            presenceSignals.trigger(k);
        }
    }

    private SortedDictionaryVersion<K, V> own(SortedDictionaryVersion<K, V> picture) {
        picture.owner = this;
        return picture;
    }
}
