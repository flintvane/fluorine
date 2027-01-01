package org.fluorine.collections;

/**
 * Kind of change reported by a reactive collection snapshot's {@code diff} method.
 */
public enum ChangeKind {
    /** An element or entry was added. */
    ADDED,
    /** An element or entry was removed. */
    REMOVED,
    /** An existing element or entry was replaced with a different value. */
    UPDATED
}
