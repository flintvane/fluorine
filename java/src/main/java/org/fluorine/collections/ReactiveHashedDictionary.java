package org.fluorine.collections;

import java.util.ArrayList;
import java.util.Collections;
import java.util.Iterator;
import java.util.List;
import java.util.Map;
import java.util.NoSuchElementException;
import java.util.Objects;
import java.util.Optional;
import java.util.function.BiPredicate;
import java.util.function.ToIntFunction;
import org.fluorine.Register;
import org.fluorine.Signal;
import org.fluorine.collections.CollectionChanges.EntryChange;
import org.fluorine.collections.CollectionChanges.KeyValue;

/**
 * A reactive dictionary backed by a persistent 32-way {@link HashTrie} with structural sharing
 * and subtree-skipping {@code diff(previous)}.
 *
 * @param <K> key type
 * @param <V> value type
 */
public final class ReactiveHashedDictionary<K, V>
        extends ReactiveCollection<ReactiveHashedDictionary.HashedDictionaryVersion<K, V>> {

    /** Immutable snapshot of a {@link ReactiveHashedDictionary}. */
    public static final class HashedDictionaryVersion<K, V> implements Iterable<KeyValue<K, V>> {
        private Object owner;
        final HashTrie.Node<KeyValue<K, V>> root;
        private final ToIntFunction<? super K> hashFn;
        private final BiPredicate<? super K, ? super K> keyEquals;
        private final BiPredicate<? super V, ? super V> valueEquals;

        HashedDictionaryVersion(
                HashTrie.Node<KeyValue<K, V>> root,
                ToIntFunction<? super K> hashFn,
                BiPredicate<? super K, ? super K> keyEquals,
                BiPredicate<? super V, ? super V> valueEquals) {
            this.root = root;
            this.hashFn = hashFn;
            this.keyEquals = keyEquals;
            this.valueEquals = valueEquals;
        }

        public int size() {
            return HashTrie.count(root);
        }

        public boolean isEmpty() {
            return root == null;
        }

        public boolean containsKey(K key) {
            NonNull.key(key);
            return HashTrie.find(root, key, hashFn, KeyValue::key, keyEquals).found();
        }

        public V get(K key) {
            NonNull.key(key);
            var res = HashTrie.find(root, key, hashFn, KeyValue::key, keyEquals);
            if (!res.found()) {
                throw new NoSuchElementException("Key not found: " + key);
            }
            return res.entry().value();
        }

        public Optional<V> tryGet(K key) {
            NonNull.key(key);
            var res = HashTrie.find(root, key, hashFn, KeyValue::key, keyEquals);
            return res.found() ? Optional.of(res.entry().value()) : Optional.empty();
        }

        public List<KeyValue<K, V>> entries() {
            List<KeyValue<K, V>> out = new ArrayList<>(size());
            HashTrie.iterate(root).forEach(out::add);
            return Collections.unmodifiableList(out);
        }

        public List<K> keys() {
            List<K> out = new ArrayList<>(size());
            for (KeyValue<K, V> kv : HashTrie.iterate(root)) {
                out.add(kv.key());
            }
            return Collections.unmodifiableList(out);
        }

        @Override
        public Iterator<KeyValue<K, V>> iterator() {
            return HashTrie.iterate(root).iterator();
        }

        public List<EntryChange<K, V>> diff(HashedDictionaryVersion<K, V> previous) {
            if (previous != null && previous.owner != this.owner) {
                throw new org.fluorine.ReactiveException(
                    "Versions can only be compared if they come from the same hashed dictionary.");
            }
            HashTrie.Node<KeyValue<K, V>> oldRoot = previous == null ? null : previous.root;
            List<EntryChange<K, V>> out = new ArrayList<>();
            HashTrie.diff(
                    oldRoot,
                    root,
                    KeyValue::key,
                    keyEquals,
                    (a, b) -> SignalMap.same(a.value(), b.value(), valueEquals),
                    d -> {
                        switch (d.kind()) {
                            case ADDED -> out.add(new EntryChange<>(
                                    ChangeKind.ADDED, d.newEntry().key(), null, d.newEntry().value()));
                            case REMOVED -> out.add(new EntryChange<>(
                                    ChangeKind.REMOVED, d.oldEntry().key(), d.oldEntry().value(), null));
                            case UPDATED -> out.add(new EntryChange<>(
                                    ChangeKind.UPDATED, d.newEntry().key(), d.oldEntry().value(), d.newEntry().value()));
                        }
                    });
            return out;
        }

        @Override
        public String toString() {
            return "HashedDictionaryVersion" + entries();
        }
    }

    private final Object stateLock = new Object();
    private HashTrie.Node<KeyValue<K, V>> root;
    private final ToIntFunction<? super K> hashFn;
    private final BiPredicate<? super K, ? super K> keyEquals;
    private final BiPredicate<? super V, ? super V> valueEquals;
    private final Signal countSignal = new Signal();
    private final SignalMap<K> keySignals;
    private final SignalMap<K> presenceSignals;

    public ReactiveHashedDictionary() {
        this(null, null, null, null, null);
    }

    public ReactiveHashedDictionary(Map<? extends K, ? extends V> initial) {
        this(initial, null, null, null, null);
    }

    public ReactiveHashedDictionary(
            Map<? extends K, ? extends V> initial,
            ToIntFunction<? super K> hashFn,
            BiPredicate<? super K, ? super K> keyEquals,
            BiPredicate<? super V, ? super V> valueEquals) {
        this(initial, null, hashFn, keyEquals, valueEquals);
    }

    public ReactiveHashedDictionary(
            Map<? extends K, ? extends V> initial,
            String name,
            ToIntFunction<? super K> hashFn,
            BiPredicate<? super K, ? super K> keyEquals,
            BiPredicate<? super V, ? super V> valueEquals) {
        super(buildInitial(initial, hashFn, keyEquals, valueEquals), name, (a, b) -> a == b);
        peekValue().owner = this;
        this.hashFn = hashFn != null ? hashFn : HashTrie::defaultHash;
        this.keyEquals = keyEquals != null ? keyEquals : Objects::equals;
        this.valueEquals = valueEquals;
        this.root = peekValue().root;
        this.keySignals = new SignalMap<>(keyEquals);
        this.presenceSignals = new SignalMap<>(keyEquals);
    }

    private static <K, V> HashedDictionaryVersion<K, V> buildInitial(
            Map<? extends K, ? extends V> initial,
            ToIntFunction<? super K> hashFn,
            BiPredicate<? super K, ? super K> keyEquals,
            BiPredicate<? super V, ? super V> valueEquals) {
        ToIntFunction<? super K> hf = hashFn != null ? hashFn : HashTrie::defaultHash;
        BiPredicate<? super K, ? super K> ke = keyEquals != null ? keyEquals : Objects::equals;
        HashTrie.Node<KeyValue<K, V>> r = null;
        if (initial != null) {
            for (Map.Entry<? extends K, ? extends V> e : NonNull.map(initial, "initial")) {
                r = HashTrie.add(r, new KeyValue<>(e.getKey(), e.getValue()), hf, KeyValue::key, ke, true, null).root();
            }
        }
        return new HashedDictionaryVersion<>(r, hf, ke, valueEquals);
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

    /** Returns whether {@code key} is present. Subscribes to presence only: replacing the value does not rerun the reader. */
    public boolean containsKey(K key) {
        NonNull.key(key);
        presenceSignals.recordRead(key);
        synchronized (stateLock) {
            return HashTrie.find(root, key, hashFn, KeyValue::key, keyEquals).found();
        }
    }

    public V get(K key) {
        NonNull.key(key);
        keySignals.recordRead(key);
        synchronized (stateLock) {
            var res = HashTrie.find(root, key, hashFn, KeyValue::key, keyEquals);
            if (!res.found()) {
                throw new NoSuchElementException("Key not found: " + key);
            }
            return res.entry().value();
        }
    }

    public Optional<V> tryGet(K key) {
        NonNull.key(key);
        keySignals.recordRead(key);
        synchronized (stateLock) {
            var res = HashTrie.find(root, key, hashFn, KeyValue::key, keyEquals);
            return res.found() ? Optional.of(res.entry().value()) : Optional.empty();
        }
    }

    public V getOrDefault(K key, V defaultValue) {
        NonNull.key(key);
        keySignals.recordRead(key);
        synchronized (stateLock) {
            var res = HashTrie.find(root, key, hashFn, KeyValue::key, keyEquals);
            return res.found() ? res.entry().value() : defaultValue;
        }
    }

    public boolean set(K key, V value) {
        NonNull.key(key);
        NonNull.value(value);
        boolean isNew;
        HashedDictionaryVersion<K, V> next;
        synchronized (stateLock) {
            var res = HashTrie.add(
                    root,
                    new KeyValue<>(key, value),
                    hashFn,
                    KeyValue::key,
                    keyEquals,
                    true,
                    (a, b) -> SignalMap.same(a.value(), b.value(), valueEquals));
            if (!res.changed()) {
                return false;
            }
            isNew = !res.replaced();
            root = res.root();
            next = own(new HashedDictionaryVersion<>(root, hashFn, keyEquals, valueEquals));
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
        HashedDictionaryVersion<K, V> next;
        synchronized (stateLock) {
            var res = HashTrie.remove(root, key, hashFn, KeyValue::key, keyEquals);
            if (!res.removed()) {
                return false;
            }
            root = res.root();
            next = own(new HashedDictionaryVersion<>(root, hashFn, keyEquals, valueEquals));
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
        HashedDictionaryVersion<K, V> next;
        synchronized (stateLock) {
            HashTrie.Node<KeyValue<K, V>> cur = root;
            for (Map.Entry<? extends K, ? extends V> e : checkedInput) {
                var res = HashTrie.add(
                        cur,
                        new KeyValue<>(e.getKey(), e.getValue()),
                        hashFn,
                        KeyValue::key,
                        keyEquals,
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
            next = own(new HashedDictionaryVersion<>(root, hashFn, keyEquals, valueEquals));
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
        HashedDictionaryVersion<K, V> next;
        synchronized (stateLock) {
            if (root == null) {
                return;
            }
            for (KeyValue<K, V> kv : HashTrie.iterate(root)) {
                removedKeys.add(kv.key());
            }
            root = null;
            next = own(new HashedDictionaryVersion<>(null, hashFn, keyEquals, valueEquals));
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
        HashedDictionaryVersion<K, V> next;
        synchronized (stateLock) {
            HashTrie.Node<KeyValue<K, V>> newRoot = null;
            for (Map.Entry<? extends K, ? extends V> e : checkedInput) {
                newRoot = HashTrie.add(
                        newRoot,
                        new KeyValue<>(e.getKey(), e.getValue()),
                        hashFn,
                        KeyValue::key,
                        keyEquals,
                        true,
                        null).root();
            }
            HashTrie.diff(
                    root,
                    newRoot,
                    KeyValue::key,
                    keyEquals,
                    (a, b) -> SignalMap.same(a.value(), b.value(), valueEquals),
                    d -> {
                        changed.add(d.newEntry() != null ? d.newEntry().key() : d.oldEntry().key());
                        if (d.kind() != ChangeKind.UPDATED) {
                            presenceChanged.add(d.newEntry() != null ? d.newEntry().key() : d.oldEntry().key());
                        }
                    });
            if (changed.isEmpty()) {
                return;
            }
            countChanged = HashTrie.count(root) != HashTrie.count(newRoot);
            root = newRoot;
            next = own(new HashedDictionaryVersion<>(root, hashFn, keyEquals, valueEquals));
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

    private HashedDictionaryVersion<K, V> own(HashedDictionaryVersion<K, V> picture) {
        picture.owner = this;
        return picture;
    }
}
