package org.fluorine.collections;

import java.util.Objects;

/**
 * Shared immutable entry and diff record types used across Fluorine's reactive collections.
 */
public final class CollectionChanges {

    private CollectionChanges() {}

    /** An immutable key-value pair. */
    public record KeyValue<K, V>(K key, V value) {}

    /** A diff entry for an indexed collection (list, array, queue). */
    public record IndexChange<T>(ChangeKind kind, int index, T oldValue, T newValue) {}

    /** A diff entry for a set collection. */
    public record ElementChange<T>(ChangeKind kind, T element) {}

    /** A diff entry for a dictionary collection. */
    public record EntryChange<K, V>(ChangeKind kind, K key, V oldValue, V newValue) {}

    /** A diff entry for a multi-dictionary collection (added or removed key-value pair). */
    public record MultiEntryChange<K, V>(ChangeKind kind, K key, V value) {}

    static boolean defaultEquals(Object a, Object b) {
        return Objects.equals(a, b);
    }
}
