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
import org.fluorine.Register;
import org.fluorine.Signal;
import org.fluorine.collections.CollectionChanges.EntryChange;
import org.fluorine.collections.CollectionChanges.KeyValue;

/**
 * A reactive key-value dictionary with immutable {@link DictionaryVersion} snapshots and
 * per-key / count subscriptions. Accepts {@code null} keys and values.
 *
 * @param <K> key type
 * @param <V> value type
 */
public final class ReactiveDictionary<K, V> extends Register<ReactiveDictionary.DictionaryVersion<K, V>> {

    /** Immutable snapshot of a {@link ReactiveDictionary}. */
    public static final class DictionaryVersion<K, V> implements Iterable<KeyValue<K, V>> {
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
            return findEntry(key) != null;
        }

        public V get(K key) {
            KeyValue<K, V> kv = findEntry(key);
            if (kv == null) {
                throw new NoSuchElementException("Key not found: " + key);
            }
            return kv.value();
        }

        public Optional<V> tryGet(K key) {
            KeyValue<K, V> kv = findEntry(key);
            return kv == null ? Optional.empty() : Optional.ofNullable(kv.value());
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
    }

    private final Object stateLock = new Object();
    private final List<KeyValue<K, V>> entries = new ArrayList<>();
    private final BiPredicate<? super K, ? super K> keyEquals;
    private final BiPredicate<? super V, ? super V> valueEquals;
    private final Signal countSignal = new Signal();
    private final SignalMap<K> keySignals;

    public ReactiveDictionary() {
        this(null, null, null, null);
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
        this.keyEquals = keyEquals;
        this.valueEquals = valueEquals;
        this.keySignals = new SignalMap<>(keyEquals);
        this.entries.addAll(fromMap(initial, keyEquals));
    }

    private static <K, V> List<KeyValue<K, V>> fromMap(
            Map<? extends K, ? extends V> map,
            BiPredicate<? super K, ? super K> keyEquals) {
        List<KeyValue<K, V>> out = new ArrayList<>();
        if (map == null) {
            return out;
        }
        for (Map.Entry<? extends K, ? extends V> e : map.entrySet()) {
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
        countSignal.recordRead();
        synchronized (stateLock) {
            return entries.size();
        }
    }

    public boolean isEmpty() {
        return size() == 0;
    }

    public boolean containsKey(K key) {
        keySignals.recordRead(key);
        synchronized (stateLock) {
            return indexOfKeyLocked(key) >= 0;
        }
    }

    /**
     * Returns the value for {@code key}. Records a dependency on {@code key} even when absent,
     * then throws {@link NoSuchElementException} if missing.
     */
    public V get(K key) {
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
        keySignals.recordRead(key);
        synchronized (stateLock) {
            int idx = indexOfKeyLocked(key);
            return idx < 0 ? Optional.empty() : Optional.ofNullable(entries.get(idx).value());
        }
    }

    public V getOrDefault(K key, V defaultValue) {
        keySignals.recordRead(key);
        synchronized (stateLock) {
            int idx = indexOfKeyLocked(key);
            return idx < 0 ? defaultValue : entries.get(idx).value();
        }
    }

    /** Sets {@code key} to {@code value}. Returns {@code true} if the dictionary changed. */
    public boolean set(K key, V value) {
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
            next = new DictionaryVersion<>(entries, keyEquals, valueEquals);
        }
        setValue(next);
        if (isNew) {
            countSignal.triggerReactions();
        }
        keySignals.trigger(key);
        return true;
    }

    /** Alias for {@link #set(Object, Object)}. */
    public boolean put(K key, V value) {
        return set(key, value);
    }

    /** Removes {@code key}. Returns {@code true} if present and removed. */
    public boolean remove(K key) {
        DictionaryVersion<K, V> next;
        synchronized (stateLock) {
            int idx = indexOfKeyLocked(key);
            if (idx < 0) {
                return false;
            }
            entries.remove(idx);
            next = new DictionaryVersion<>(entries, keyEquals, valueEquals);
        }
        setValue(next);
        countSignal.triggerReactions();
        keySignals.trigger(key);
        return true;
    }

    public void putAll(Map<? extends K, ? extends V> toAdd) {
        Objects.requireNonNull(toAdd, "toAdd");
        List<K> changedKeys = new ArrayList<>();
        boolean countChanged = false;
        DictionaryVersion<K, V> next;
        synchronized (stateLock) {
            for (Map.Entry<? extends K, ? extends V> e : toAdd.entrySet()) {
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
                    countChanged = true;
                }
            }
            if (changedKeys.isEmpty()) {
                return;
            }
            next = new DictionaryVersion<>(entries, keyEquals, valueEquals);
        }
        setValue(next);
        if (countChanged) {
            countSignal.triggerReactions();
        }
        for (K k : changedKeys) {
            keySignals.trigger(k);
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
            next = new DictionaryVersion<>(List.of(), keyEquals, valueEquals);
        }
        setValue(next);
        countSignal.triggerReactions();
        for (K k : removedKeys) {
            keySignals.trigger(k);
        }
    }

    public void replaceAll(Map<? extends K, ? extends V> replacement) {
        Objects.requireNonNull(replacement, "replacement");
        List<KeyValue<K, V>> nextEntries = fromMap(replacement, keyEquals);
        List<K> changedKeys = new ArrayList<>();
        boolean countChanged;
        DictionaryVersion<K, V> next;
        synchronized (stateLock) {
            for (KeyValue<K, V> o : entries) {
                KeyValue<K, V> n = findIn(nextEntries, o.key());
                if (n == null || !SignalMap.same(o.value(), n.value(), valueEquals)) {
                    changedKeys.add(o.key());
                }
            }
            for (KeyValue<K, V> n : nextEntries) {
                if (indexOfKeyLocked(n.key()) < 0) {
                    changedKeys.add(n.key());
                }
            }
            if (changedKeys.isEmpty()) {
                return;
            }
            countChanged = entries.size() != nextEntries.size();
            entries.clear();
            entries.addAll(nextEntries);
            next = new DictionaryVersion<>(entries, keyEquals, valueEquals);
        }
        setValue(next);
        if (countChanged) {
            countSignal.triggerReactions();
        }
        for (K k : changedKeys) {
            keySignals.trigger(k);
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

    private KeyValue<K, V> findIn(List<KeyValue<K, V>> list, K key) {
        for (KeyValue<K, V> kv : list) {
            if (SignalMap.same(kv.key(), key, keyEquals)) {
                return kv;
            }
        }
        return null;
    }
}
