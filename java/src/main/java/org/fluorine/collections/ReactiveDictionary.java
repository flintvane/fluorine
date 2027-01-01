package org.fluorine.collections;

import java.util.Collection;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Iterator;
import java.util.List;
import java.util.Map;
import java.util.NoSuchElementException;
import java.util.Objects;
import java.util.Optional;
import java.util.function.BiPredicate;
import org.fluorine.ReactiveException;
import org.fluorine.Register;
import org.fluorine.Signal;
import org.fluorine.collections.CollectionChanges.EntryChange;
import org.fluorine.collections.CollectionChanges.KeyValue;

/**
 * A reactive key-value dictionary with immutable {@link DictionaryVersion} snapshots and
 * per-key / count subscriptions. Does not accept {@code null} keys or values.
 *
 * @param <K> key type
 * @param <V> value type
 */
public final class ReactiveDictionary<K, V> extends ReactiveCollection<ReactiveDictionary.DictionaryVersion<K, V>> {

    /** Immutable snapshot of a {@link ReactiveDictionary}. */
    public static final class DictionaryVersion<K, V> implements Iterable<KeyValue<K, V>> {
        private Object owner;
        private final List<KeyValue<K, V>> entries;
        private final BiPredicate<? super K, ? super K> keyEquals;
        private final BiPredicate<? super V, ? super V> valueEquals;

        DictionaryVersion(
                List<KeyValue<K, V>> entries,
                BiPredicate<? super K, ? super K> keyEquals,
                BiPredicate<? super V, ? super V> valueEquals) {
            this.entries = Collections.unmodifiableList(new ArrayList<>(entries));
            this.keyEquals = keyEquals;
            this.valueEquals = valueEquals;
        }

        public List<KeyValue<K, V>> entries() {
            return entries;
        }

        public List<K> keys() {
            List<K> out = new ArrayList<>(entries.size());
            for (KeyValue<K, V> kv : entries) {
                out.add(kv.key());
            }
            return Collections.unmodifiableList(out);
        }

        public int size() {
            return entries.size();
        }

        public boolean isEmpty() {
            return entries.isEmpty();
        }

        public boolean containsKey(K key) {
            NonNull.key(key);
            return findEntry(key) != null;
        }

        public V get(K key) {
            NonNull.key(key);
            KeyValue<K, V> kv = findEntry(key);
            if (kv == null) {
                throw new NoSuchElementException("Key not found: " + key);
            }
            return kv.value();
        }

        public Optional<V> tryGet(K key) {
            NonNull.key(key);
            KeyValue<K, V> kv = findEntry(key);
            return kv == null ? Optional.empty() : Optional.of(kv.value());
        }

        private KeyValue<K, V> findEntry(K key) {
            for (KeyValue<K, V> kv : entries) {
                if (SignalMap.same(kv.key(), key, keyEquals)) {
                    return kv;
                }
            }
            return null;
        }

        @Override
        public Iterator<KeyValue<K, V>> iterator() {
            return entries.iterator();
        }

        public List<EntryChange<K, V>> diff(DictionaryVersion<K, V> previous) {
            if (previous != null && previous.owner != this.owner) {
                throw new org.fluorine.ReactiveException(
                    "Versions can only be compared if they come from the same dictionary.");
            }
            List<EntryChange<K, V>> out = new ArrayList<>();
            List<KeyValue<K, V>> oldEntries = previous == null ? List.of() : previous.entries;
            for (KeyValue<K, V> o : oldEntries) {
                KeyValue<K, V> n = findEntry(o.key());
                if (n == null) {
                    out.add(new EntryChange<>(ChangeKind.REMOVED, o.key(), o.value(), null));
                } else if (!SignalMap.same(o.value(), n.value(), valueEquals)) {
                    out.add(new EntryChange<>(ChangeKind.UPDATED, n.key(), o.value(), n.value()));
                }
            }
            for (KeyValue<K, V> n : entries) {
                boolean found = false;
                for (KeyValue<K, V> o : oldEntries) {
                    if (SignalMap.same(o.key(), n.key(), keyEquals)) {
                        found = true;
                        break;
                    }
                }
                if (!found) {
                    out.add(new EntryChange<>(ChangeKind.ADDED, n.key(), null, n.value()));
                }
            }
            return out;
        }

        @Override
        public String toString() {
            return "DictionaryVersion" + entries;
        }
    }

    private final Object stateLock = new Object();
    private final List<KeyValue<K, V>> entries = new ArrayList<>();
    private final BiPredicate<? super K, ? super K> keyEquals;
    private final BiPredicate<? super V, ? super V> valueEquals;
    private final Signal countSignal = new Signal();
    private final SignalMap<K> keySignals;
    private final SignalMap<K> presenceSignals;

    public ReactiveDictionary() {
        this(Map.of(), null, null, null);
    }

    public ReactiveDictionary(Map<? extends K, ? extends V> initial) {
        this(initial, null, null, null);
    }

    public ReactiveDictionary(
            Map<? extends K, ? extends V> initial,
            BiPredicate<? super K, ? super K> keyEquals,
            BiPredicate<? super V, ? super V> valueEquals) {
        this(initial, null, keyEquals, valueEquals);
    }

    public ReactiveDictionary(
            Map<? extends K, ? extends V> initial,
            String name,
            BiPredicate<? super K, ? super K> keyEquals,
            BiPredicate<? super V, ? super V> valueEquals) {
        super(new DictionaryVersion<>(fromMap(initial, keyEquals), keyEquals, valueEquals),
              name, (a, b) -> a == b);
        peekValue().owner = this;
        this.keyEquals = keyEquals;
        this.valueEquals = valueEquals;
        this.keySignals = new SignalMap<>(keyEquals);
        this.presenceSignals = new SignalMap<>(keyEquals);
        this.entries.addAll(peekValue().entries());
    }

    private static <K, V> List<KeyValue<K, V>> fromMap(
            Map<? extends K, ? extends V> map,
            BiPredicate<? super K, ? super K> keyEquals) {
        List<KeyValue<K, V>> out = new ArrayList<>();
        Objects.requireNonNull(map, "initial");
        for (Map.Entry<? extends K, ? extends V> e : NonNull.map(map, "initial")) {
            int idx = -1;
            for (int i = 0; i < out.size(); i++) {
                if (SignalMap.same(out.get(i).key(), e.getKey(), keyEquals)) {
                    idx = i;
                    break;
                }
            }
            KeyValue<K, V> kv = new KeyValue<>(e.getKey(), e.getValue());
            if (idx >= 0) {
                out.set(idx, kv);
            } else {
                out.add(kv);
            }
        }
        return out;
    }

    public int size() {
        recordRead();
        synchronized (stateLock) {
            return entries.size();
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
            return indexOfKeyLocked(key) >= 0;
        }
    }

    /**
     * Returns the value for {@code key}. Records a dependency on {@code key} even when absent,
     * then throws {@link NoSuchElementException} if missing.
     */
    public V get(K key) {
        NonNull.key(key);
        keySignals.recordRead(key);
        synchronized (stateLock) {
            int idx = indexOfKeyLocked(key);
            if (idx < 0) {
                throw new NoSuchElementException("Key not found: " + key);
            }
            return entries.get(idx).value();
        }
    }

    public Optional<V> tryGet(K key) {
        NonNull.key(key);
        keySignals.recordRead(key);
        synchronized (stateLock) {
            int idx = indexOfKeyLocked(key);
            return idx < 0 ? Optional.empty() : Optional.of(entries.get(idx).value());
        }
    }

    public V getOrDefault(K key, V defaultValue) {
        NonNull.key(key);
        keySignals.recordRead(key);
        synchronized (stateLock) {
            int idx = indexOfKeyLocked(key);
            return idx < 0 ? defaultValue : entries.get(idx).value();
        }
    }

    /** Sets {@code key} to {@code value}. Returns {@code true} if the dictionary changed. */
    public boolean set(K key, V value) {
        NonNull.key(key);
        NonNull.value(value);
        boolean isNew;
        DictionaryVersion<K, V> next;
        synchronized (stateLock) {
            int idx = indexOfKeyLocked(key);
            if (idx >= 0) {
                KeyValue<K, V> prev = entries.get(idx);
                if (SignalMap.same(prev.value(), value, valueEquals)) {
                    return false;
                }
                entries.set(idx, new KeyValue<>(prev.key(), value));
                isNew = false;
            } else {
                entries.add(new KeyValue<>(key, value));
                isNew = true;
            }
            next = own(new DictionaryVersion<>(entries, keyEquals, valueEquals));
        }
        publishValue(next);
        if (isNew) {
            countSignal.triggerReactions();
            presenceSignals.trigger(key);
        }
        keySignals.trigger(key);
        return true;
    }

    /** Alias for {@link #set(Object, Object)}. */
    public boolean put(K key, V value) {
        NonNull.key(key);
        NonNull.value(value);
        return set(key, value);
    }

    /** Removes {@code key}. Returns {@code true} if present and removed. */
    public boolean remove(K key) {
        NonNull.key(key);
        DictionaryVersion<K, V> next;
        synchronized (stateLock) {
            int idx = indexOfKeyLocked(key);
            if (idx < 0) {
                return false;
            }
            entries.remove(idx);
            next = own(new DictionaryVersion<>(entries, keyEquals, valueEquals));
        }
        publishValue(next);
        countSignal.triggerReactions();
        presenceSignals.trigger(key);
        keySignals.trigger(key);
        return true;
    }

    public void putAll(Map<? extends K, ? extends V> toAdd) {
        var checkedInput = NonNull.map(toAdd, "toAdd");
        List<K> changedKeys = new ArrayList<>();
        List<K> addedKeys = new ArrayList<>();
        boolean countChanged = false;
        DictionaryVersion<K, V> next;
        synchronized (stateLock) {
            for (Map.Entry<? extends K, ? extends V> e : checkedInput) {
                int idx = indexOfKeyLocked(e.getKey());
                if (idx >= 0) {
                    KeyValue<K, V> prev = entries.get(idx);
                    if (!SignalMap.same(prev.value(), e.getValue(), valueEquals)) {
                        entries.set(idx, new KeyValue<>(prev.key(), e.getValue()));
                        changedKeys.add(e.getKey());
                    }
                } else {
                    entries.add(new KeyValue<>(e.getKey(), e.getValue()));
                    changedKeys.add(e.getKey());
                    addedKeys.add(e.getKey());
                    countChanged = true;
                }
            }
            if (changedKeys.isEmpty()) {
                return;
            }
            next = own(new DictionaryVersion<>(entries, keyEquals, valueEquals));
        }
        publishValue(next);
        if (countChanged) {
            countSignal.triggerReactions();
        }
        for (K k : changedKeys) {
            keySignals.trigger(k);
        }
        for (K k : addedKeys) {
            presenceSignals.trigger(k);
        }
    }

    public void clear() {
        List<K> removedKeys;
        DictionaryVersion<K, V> next;
        synchronized (stateLock) {
            if (entries.isEmpty()) {
                return;
            }
            removedKeys = new ArrayList<>(entries.size());
            for (KeyValue<K, V> kv : entries) {
                removedKeys.add(kv.key());
            }
            entries.clear();
            next = own(new DictionaryVersion<>(List.of(), keyEquals, valueEquals));
        }
        publishValue(next);
        countSignal.triggerReactions();
        for (K k : removedKeys) {
            keySignals.trigger(k);
            presenceSignals.trigger(k);
        }
    }

    public void replaceAll(Map<? extends K, ? extends V> replacement) {
        NonNull.map(replacement, "replacement");
        List<KeyValue<K, V>> nextEntries = fromMap(replacement, keyEquals);
        List<K> changedKeys = new ArrayList<>();
        List<K> presenceChanged = new ArrayList<>();
        boolean countChanged;
        DictionaryVersion<K, V> next;
        synchronized (stateLock) {
            for (KeyValue<K, V> o : entries) {
                KeyValue<K, V> n = findIn(nextEntries, o.key());
                if (n == null || !SignalMap.same(o.value(), n.value(), valueEquals)) {
                    changedKeys.add(o.key());
                }
                if (n == null) {
                    presenceChanged.add(o.key());
                }
            }
            for (KeyValue<K, V> n : nextEntries) {
                if (indexOfKeyLocked(n.key()) < 0) {
                    changedKeys.add(n.key());
                    presenceChanged.add(n.key());
                }
            }
            if (changedKeys.isEmpty()) {
                return;
            }
            countChanged = entries.size() != nextEntries.size();
            entries.clear();
            entries.addAll(nextEntries);
            next = own(new DictionaryVersion<>(entries, keyEquals, valueEquals));
        }
        publishValue(next);
        if (countChanged) {
            countSignal.triggerReactions();
        }
        for (K k : changedKeys) {
            keySignals.trigger(k);
        }
        for (K k : presenceChanged) {
            presenceSignals.trigger(k);
        }
    }

    private int indexOfKeyLocked(K key) {
        for (int i = 0; i < entries.size(); i++) {
            if (SignalMap.same(entries.get(i).key(), key, keyEquals)) {
                return i;
            }
        }
        return -1;
    }

    private KeyValue<K, V> findInApply(List<KeyValue<K, V>> list, K key) {
        for (KeyValue<K, V> kv : list) {
            if (SignalMap.same(kv.key(), key, keyEquals)) {
                return kv;
            }
        }
        return null;
    }

    /**
     * Applies removed, then added, then updated changes as one net write.
     * Returns {@code true} if the dictionary changed.
     */
    public boolean apply(Collection<EntryChange<K, V>> changes) {
        var checkedInput = NonNull.entryChanges(changes);
        List<K> presence = new ArrayList<>();
        List<K> values = new ArrayList<>();
        DictionaryVersion<K, V> next;
        synchronized (stateLock) {
            List<KeyValue<K, V>> nxt = new ArrayList<>(entries);
            for (EntryChange<K, V> ch : checkedInput) {
                if (ch.kind() == ChangeKind.REMOVED) {
                    int idx = indexInApply(nxt, ch.key());
                    if (idx < 0) {
                        throw new ReactiveException("Apply cannot remove a key that is not in the dictionary.");
                    }
                    nxt.remove(idx);
                }
            }
            for (EntryChange<K, V> ch : checkedInput) {
                if (ch.kind() == ChangeKind.ADDED) {
                    if (indexInApply(nxt, ch.key()) >= 0) {
                        throw new ReactiveException("Apply cannot add a key that is already in the dictionary.");
                    }
                    nxt.add(new KeyValue<>(ch.key(), ch.newValue()));
                }
            }
            for (EntryChange<K, V> ch : checkedInput) {
                if (ch.kind() == ChangeKind.UPDATED) {
                    int idx = indexInApply(nxt, ch.key());
                    if (idx < 0) {
                        throw new ReactiveException("Apply cannot update a key that is not in the dictionary.");
                    }
                    KeyValue<K, V> prev = nxt.get(idx);
                    if (!SignalMap.same(prev.value(), ch.newValue(), valueEquals)) {
                        nxt.set(idx, new KeyValue<>(prev.key(), ch.newValue()));
                    }
                }
            }
            for (KeyValue<K, V> n : nxt) {
                KeyValue<K, V> o = findInApply(entries, n.key());
                if (o == null) {
                    presence.add(n.key());
                    values.add(n.key());
                } else if (o.key() != n.key() || !SignalMap.same(o.value(), n.value(), valueEquals)) {
                    values.add(n.key());
                }
            }
            for (KeyValue<K, V> o : entries) {
                if (findInApply(nxt, o.key()) == null) {
                    presence.add(o.key());
                    values.add(o.key());
                }
            }
            if (values.isEmpty() && presence.isEmpty()) {
                return false;
            }
            entries.clear();
            entries.addAll(nxt);
            next = own(new DictionaryVersion<>(entries, keyEquals, valueEquals));
        }
        publishValue(next);
        for (K k : presence) {
            presenceSignals.trigger(k);
        }
        for (K k : values) {
            keySignals.trigger(k);
        }
        return true;
    }

    private int indexInApply(List<KeyValue<K, V>> list, K key) {
        for (int i = 0; i < list.size(); i++) {
            if (SignalMap.same(list.get(i).key(), key, keyEquals)) {
                return i;
            }
        }
        return -1;
    }

    private KeyValue<K, V> findIn(List<KeyValue<K, V>> list, K key) {
        int i = indexInApply(list, key);
        return i < 0 ? null : list.get(i);
    }

    private DictionaryVersion<K, V> own(DictionaryVersion<K, V> picture) {
        picture.owner = this;
        return picture;
    }
}
