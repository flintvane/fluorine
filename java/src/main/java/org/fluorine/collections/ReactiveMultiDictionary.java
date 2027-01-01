package org.fluorine.collections;

import java.util.ArrayList;
import java.util.Collection;
import java.util.Collections;
import java.util.Comparator;
import java.util.Iterator;
import java.util.List;
import java.util.function.BiPredicate;
import org.fluorine.Register;
import org.fluorine.Signal;
import org.fluorine.collections.CollectionChanges.KeyValue;
import org.fluorine.collections.CollectionChanges.MultiEntryChange;

/**
 * A reactive multi-dictionary mapping each key to a distinct set of values (empty groups are
 * automatically removed), with immutable {@link MultiDictionaryVersion} snapshots and
 * fine-grained key, pair, key-count, and total-count subscriptions.
 *
 * @param <K> key type
 * @param <V> value type
 */
public final class ReactiveMultiDictionary<K, V>
        extends ReactiveCollection<ReactiveMultiDictionary.MultiDictionaryVersion<K, V>> {

    private record Group<K, V>(K key, List<V> values) {}

    /** Immutable snapshot of a {@link ReactiveMultiDictionary}. */
    public static final class MultiDictionaryVersion<K, V> implements Iterable<KeyValue<K, V>> {
        private Object owner;
        private final List<Group<K, V>> groups;
        private final int totalCount;
        private final BiPredicate<? super K, ? super K> keyEquals;
        private final BiPredicate<? super V, ? super V> valueEquals;

        MultiDictionaryVersion(
                List<Group<K, V>> groups,
                BiPredicate<? super K, ? super K> keyEquals,
                BiPredicate<? super V, ? super V> valueEquals) {
            List<Group<K, V>> copy = new ArrayList<>(groups.size());
            int total = 0;
            for (Group<K, V> g : groups) {
                List<V> vals = Collections.unmodifiableList(new ArrayList<>(g.values()));
                copy.add(new Group<>(g.key(), vals));
                total += vals.size();
            }
            this.groups = Collections.unmodifiableList(copy);
            this.totalCount = total;
            this.keyEquals = keyEquals;
            this.valueEquals = valueEquals;
        }

        public int keyCount() {
            return groups.size();
        }

        public int totalCount() {
            return totalCount;
        }

        public boolean isEmpty() {
            return totalCount == 0;
        }

        public boolean containsKey(K key) {
            NonNull.key(key);
            return findGroup(key) != null;
        }

        public boolean contains(K key, V value) {
            NonNull.key(key);
            NonNull.value(value);
            Group<K, V> g = findGroup(key);
            if (g == null) {
                return false;
            }
            for (V v : g.values()) {
                if (SignalMap.same(v, value, valueEquals)) {
                    return true;
                }
            }
            return false;
        }

        public List<V> getValues(K key) {
            NonNull.key(key);
            Group<K, V> g = findGroup(key);
            return g == null ? List.of() : g.values();
        }

        public List<K> keys() {
            List<K> out = new ArrayList<>(groups.size());
            for (Group<K, V> g : groups) {
                out.add(g.key());
            }
            return Collections.unmodifiableList(out);
        }

        public List<KeyValue<K, V>> entries() {
            List<KeyValue<K, V>> out = new ArrayList<>(totalCount);
            for (Group<K, V> g : groups) {
                for (V v : g.values()) {
                    out.add(new KeyValue<>(g.key(), v));
                }
            }
            return Collections.unmodifiableList(out);
        }

        @Override
        public Iterator<KeyValue<K, V>> iterator() {
            return entries().iterator();
        }

        public List<MultiEntryChange<K, V>> diff(MultiDictionaryVersion<K, V> previous) {
            if (previous != null && previous.owner != this.owner) {
                throw new org.fluorine.ReactiveException(
                    "Versions can only be compared if they come from the same multi-dictionary.");
            }
            List<MultiEntryChange<K, V>> out = new ArrayList<>();
            List<Group<K, V>> oldGroups = previous == null ? List.of() : previous.groups;
            for (Group<K, V> og : oldGroups) {
                for (V v : og.values()) {
                    if (!contains(og.key(), v)) {
                        out.add(new MultiEntryChange<>(ChangeKind.REMOVED, og.key(), v));
                    }
                }
            }
            for (Group<K, V> ng : groups) {
                for (V v : ng.values()) {
                    if (previous == null || !previous.contains(ng.key(), v)) {
                        out.add(new MultiEntryChange<>(ChangeKind.ADDED, ng.key(), v));
                    }
                }
            }
            return out;
        }

        private Group<K, V> findGroup(K key) {
            for (Group<K, V> g : groups) {
                if (SignalMap.same(g.key(), key, keyEquals)) {
                    return g;
                }
            }
            return null;
        }

        @Override
        public String toString() {
            return "MultiDictionaryVersion" + entries();
        }
    }

    private final Object stateLock = new Object();
    private final List<Group<K, V>> groups = new ArrayList<>();
    private final BiPredicate<? super K, ? super K> keyEquals;
    private final BiPredicate<? super V, ? super V> valueEquals;
    private final Comparator<? super K> keyCompare;
    private final Comparator<? super V> valueCompare;
    private final Signal keyCountSignal = new Signal();
    private final Signal totalCountSignal = new Signal();
    private final SignalMap<K> keySignals;
    private final SignalMap<K> presenceSignals;
    private final SignalMap<KeyValue<K, V>> pairSignals;

    public ReactiveMultiDictionary() {
        this(null, null, null, null, null, null);
    }

    public ReactiveMultiDictionary(
            BiPredicate<? super K, ? super K> keyEquals,
            BiPredicate<? super V, ? super V> valueEquals) {
        this(null, null, keyEquals, valueEquals, null, null);
    }

    public ReactiveMultiDictionary(
            Collection<KeyValue<K, V>> initial,
            String name,
            BiPredicate<? super K, ? super K> keyEquals,
            BiPredicate<? super V, ? super V> valueEquals,
            Comparator<? super K> keyCompare,
            Comparator<? super V> valueCompare) {
        super(new MultiDictionaryVersion<>(List.of(), keyEquals, valueEquals), name, (a, b) -> a == b);
        peekValue().owner = this;
        this.keyCompare = keyCompare;
        this.valueCompare = valueCompare;
        this.keyEquals = keyEquals != null
                ? keyEquals
                : (keyCompare != null ? (a, b) -> keyCompare.compare(a, b) == 0 : null);
        this.valueEquals = valueEquals != null
                ? valueEquals
                : (valueCompare != null ? (a, b) -> valueCompare.compare(a, b) == 0 : null);
        this.keySignals = new SignalMap<>(this.keyEquals);
        this.presenceSignals = new SignalMap<>(this.keyEquals);
        this.pairSignals = new SignalMap<>((a, b) ->
                SignalMap.same(a.key(), b.key(), this.keyEquals)
                && SignalMap.same(a.value(), b.value(), this.valueEquals));
        if (initial != null && !initial.isEmpty()) {
            addAll(initial);
        }
    }

    public int keyCount() {
        recordRead();
        synchronized (stateLock) {
            return groups.size();
        }
    }

    public int totalCount() {
        recordRead();
        synchronized (stateLock) {
            int total = 0;
            for (Group<K, V> g : groups) {
                total += g.values().size();
            }
            return total;
        }
    }

    public boolean isEmpty() {
        return keyCount() == 0;
    }

    /** Returns whether {@code key} has at least one value. Subscribes to presence only: adding or removing another value under a key that stays present does not rerun the reader. */
    public boolean containsKey(K key) {
        NonNull.key(key);
        presenceSignals.recordRead(key);
        synchronized (stateLock) {
            return findGroupIndexLocked(key) >= 0;
        }
    }

    public boolean contains(K key, V value) {
        NonNull.key(key);
        NonNull.value(value);
        pairSignals.recordRead(new KeyValue<>(key, value));
        synchronized (stateLock) {
            int idx = findGroupIndexLocked(key);
            if (idx < 0) {
                return false;
            }
            return containsValueLocked(groups.get(idx).values(), value);
        }
    }

    public List<V> getValues(K key) {
        NonNull.key(key);
        keySignals.recordRead(key);
        synchronized (stateLock) {
            int idx = findGroupIndexLocked(key);
            if (idx < 0) {
                return List.of();
            }
            return Collections.unmodifiableList(new ArrayList<>(groups.get(idx).values()));
        }
    }

    public int valueCount(K key) {
        NonNull.key(key);
        keySignals.recordRead(key);
        synchronized (stateLock) {
            int idx = findGroupIndexLocked(key);
            return idx < 0 ? 0 : groups.get(idx).values().size();
        }
    }

    public boolean add(K key, V value) {
        NonNull.key(key);
        NonNull.value(value);
        boolean keyAdded;
        MultiDictionaryVersion<K, V> next;
        synchronized (stateLock) {
            int idx = findGroupIndexLocked(key);
            if (idx < 0) {
                List<V> vals = new ArrayList<>();
                vals.add(value);
                groups.add(new Group<>(key, vals));
                sortGroupsLocked();
                keyAdded = true;
            } else {
                List<V> vals = groups.get(idx).values();
                if (containsValueLocked(vals, value)) {
                    return false;
                }
                vals.add(value);
                sortValuesLocked(vals);
                keyAdded = false;
            }
            next = own(new MultiDictionaryVersion<>(groups, keyEquals, valueEquals));
        }
        publishValue(next);
        totalCountSignal.triggerReactions();
        if (keyAdded) {
            keyCountSignal.triggerReactions();
            presenceSignals.trigger(key);
        }
        keySignals.trigger(key);
        pairSignals.trigger(new KeyValue<>(key, value));
        return true;
    }

    public boolean remove(K key, V value) {
        NonNull.key(key);
        NonNull.value(value);
        boolean keyRemoved = false;
        MultiDictionaryVersion<K, V> next;
        synchronized (stateLock) {
            int idx = findGroupIndexLocked(key);
            if (idx < 0) {
                return false;
            }
            List<V> vals = groups.get(idx).values();
            int vIdx = findValueIndexLocked(vals, value);
            if (vIdx < 0) {
                return false;
            }
            vals.remove(vIdx);
            if (vals.isEmpty()) {
                groups.remove(idx);
                keyRemoved = true;
            }
            next = own(new MultiDictionaryVersion<>(groups, keyEquals, valueEquals));
        }
        publishValue(next);
        totalCountSignal.triggerReactions();
        if (keyRemoved) {
            keyCountSignal.triggerReactions();
            presenceSignals.trigger(key);
        }
        keySignals.trigger(key);
        pairSignals.trigger(new KeyValue<>(key, value));
        return true;
    }

    public boolean removeKey(K key) {
        NonNull.key(key);
        List<V> removedValues;
        MultiDictionaryVersion<K, V> next;
        synchronized (stateLock) {
            int idx = findGroupIndexLocked(key);
            if (idx < 0) {
                return false;
            }
            removedValues = new ArrayList<>(groups.remove(idx).values());
            next = own(new MultiDictionaryVersion<>(groups, keyEquals, valueEquals));
        }
        publishValue(next);
        keyCountSignal.triggerReactions();
        totalCountSignal.triggerReactions();
        keySignals.trigger(key);
        presenceSignals.trigger(key);
        for (V v : removedValues) {
            pairSignals.trigger(new KeyValue<>(key, v));
        }
        return true;
    }

    public void addAll(Collection<KeyValue<K, V>> pairs) {
        var checkedInput = NonNull.pairs(pairs, "pairs");
        List<KeyValue<K, V>> addedPairs = new ArrayList<>();
        List<K> touchedKeys = new ArrayList<>();
        List<K> addedKeys = new ArrayList<>();
        boolean keyCountChanged = false;
        MultiDictionaryVersion<K, V> next;
        synchronized (stateLock) {
            for (KeyValue<K, V> kv : checkedInput) {
                int idx = findGroupIndexLocked(kv.key());
                if (idx < 0) {
                    List<V> vals = new ArrayList<>();
                    vals.add(kv.value());
                    groups.add(new Group<>(kv.key(), vals));
                    keyCountChanged = true;
                    addedKeys.add(kv.key());
                    addedPairs.add(kv);
                    addDistinctKey(touchedKeys, kv.key());
                } else {
                    List<V> vals = groups.get(idx).values();
                    if (!containsValueLocked(vals, kv.value())) {
                        vals.add(kv.value());
                        sortValuesLocked(vals);
                        addedPairs.add(kv);
                        addDistinctKey(touchedKeys, kv.key());
                    }
                }
            }
            if (addedPairs.isEmpty()) {
                return;
            }
            sortGroupsLocked();
            next = own(new MultiDictionaryVersion<>(groups, keyEquals, valueEquals));
        }
        publishValue(next);
        totalCountSignal.triggerReactions();
        if (keyCountChanged) {
            keyCountSignal.triggerReactions();
        }
        for (K k : touchedKeys) {
            keySignals.trigger(k);
        }
        for (K k : addedKeys) {
            presenceSignals.trigger(k);
        }
        for (KeyValue<K, V> kv : addedPairs) {
            pairSignals.trigger(kv);
        }
    }

    public void clear() {
        List<K> removedKeys = new ArrayList<>();
        List<KeyValue<K, V>> removedPairs = new ArrayList<>();
        MultiDictionaryVersion<K, V> next;
        synchronized (stateLock) {
            if (groups.isEmpty()) {
                return;
            }
            for (Group<K, V> g : groups) {
                removedKeys.add(g.key());
                for (V v : g.values()) {
                    removedPairs.add(new KeyValue<>(g.key(), v));
                }
            }
            groups.clear();
            next = own(new MultiDictionaryVersion<>(List.of(), keyEquals, valueEquals));
        }
        publishValue(next);
        keyCountSignal.triggerReactions();
        totalCountSignal.triggerReactions();
        for (K k : removedKeys) {
            keySignals.trigger(k);
            presenceSignals.trigger(k);
        }
        for (KeyValue<K, V> kv : removedPairs) {
            pairSignals.trigger(kv);
        }
    }

    private int findGroupIndexLocked(K key) {
        for (int i = 0; i < groups.size(); i++) {
            if (SignalMap.same(groups.get(i).key(), key, keyEquals)) {
                return i;
            }
        }
        return -1;
    }

    private boolean containsValueLocked(List<V> vals, V value) {
        return findValueIndexLocked(vals, value) >= 0;
    }

    private int findValueIndexLocked(List<V> vals, V value) {
        for (int i = 0; i < vals.size(); i++) {
            if (SignalMap.same(vals.get(i), value, valueEquals)) {
                return i;
            }
        }
        return -1;
    }

    private void addDistinctKey(List<K> list, K key) {
        for (K k : list) {
            if (SignalMap.same(k, key, keyEquals)) {
                return;
            }
        }
        list.add(key);
    }

    private void sortGroupsLocked() {
        if (keyCompare != null) {
            groups.sort((a, b) -> keyCompare.compare(a.key(), b.key()));
        }
    }

    private void sortValuesLocked(List<V> vals) {
        if (valueCompare != null) {
            vals.sort(valueCompare);
        }
    }

    private MultiDictionaryVersion<K, V> own(MultiDictionaryVersion<K, V> picture) {
        picture.owner = this;
        return picture;
    }
}
