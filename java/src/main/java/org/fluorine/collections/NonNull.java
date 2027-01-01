package org.fluorine.collections;

import static org.fluorine.collections.CollectionChanges.*;

import java.util.AbstractMap;
import java.util.ArrayList;
import java.util.Collection;
import java.util.Map;
import java.util.Objects;

/** Input checks shared by the reactive collections, which never store null. */
final class NonNull {
    private NonNull() {}

    static final String ELEMENT = "Reactive collections do not allow null elements.";
    static final String KEY = "Reactive collections do not allow null keys.";
    static final String VALUE = "Reactive collections do not allow null values.";

    static <T> T element(T item) {
        return Objects.requireNonNull(item, ELEMENT);
    }

    static <T> T key(T key) {
        return Objects.requireNonNull(key, KEY);
    }

    static <T> T value(T value) {
        return Objects.requireNonNull(value, VALUE);
    }

    /** Copies and checks every element before the caller changes anything. */
    static <T> ArrayList<T> elements(Collection<? extends T> source, String name) {
        Objects.requireNonNull(source, name);
        ArrayList<T> out = new ArrayList<>(source.size());
        for (T item : source) {
            out.add(Objects.requireNonNull(item, ELEMENT));
        }
        return out;
    }

    /** Copies and checks every key and value before the caller changes anything. */
    static <K, V> ArrayList<Map.Entry<K, V>> map(Map<? extends K, ? extends V> source, String name) {
        Objects.requireNonNull(source, name);
        ArrayList<Map.Entry<K, V>> out = new ArrayList<>(source.size());
        for (Map.Entry<? extends K, ? extends V> e : source.entrySet()) {
            K k = Objects.requireNonNull(e.getKey(), KEY);
            V v = Objects.requireNonNull(e.getValue(), VALUE);
            out.add(new AbstractMap.SimpleImmutableEntry<>(k, v));
        }
        return out;
    }

    static <K, V> ArrayList<KeyValue<K, V>> pairs(Collection<KeyValue<K, V>> source, String name) {
        Objects.requireNonNull(source, name);
        ArrayList<KeyValue<K, V>> out = new ArrayList<>(source.size());
        for (KeyValue<K, V> kv : source) {
            Objects.requireNonNull(kv, "Reactive multi-dictionary does not allow null pairs.");
            Objects.requireNonNull(kv.key(), KEY);
            Objects.requireNonNull(kv.value(), VALUE);
            out.add(kv);
        }
        return out;
    }

    static <T> ArrayList<ElementChange<T>> elementChanges(Collection<ElementChange<T>> changes) {
        Objects.requireNonNull(changes, "changes");
        ArrayList<ElementChange<T>> out = new ArrayList<>(changes.size());
        for (ElementChange<T> ch : changes) {
            Objects.requireNonNull(ch, "Reactive collections do not allow null changes.");
            Objects.requireNonNull(ch.element(), ELEMENT);
            out.add(ch);
        }
        return out;
    }

    static <K, V> ArrayList<EntryChange<K, V>> entryChanges(Collection<EntryChange<K, V>> changes) {
        Objects.requireNonNull(changes, "changes");
        ArrayList<EntryChange<K, V>> out = new ArrayList<>(changes.size());
        for (EntryChange<K, V> ch : changes) {
            Objects.requireNonNull(ch, "Reactive collections do not allow null changes.");
            Objects.requireNonNull(ch.key(), KEY);
            // Diffs use null for the absent side of an added or removed entry.
            if (ch.kind() == ChangeKind.ADDED || ch.kind() == ChangeKind.UPDATED) {
                Objects.requireNonNull(ch.newValue(), VALUE);
            }
            out.add(ch);
        }
        return out;
    }
}
