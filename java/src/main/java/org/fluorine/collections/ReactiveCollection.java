package org.fluorine.collections;

import org.fluorine.ReactiveException;
import org.fluorine.Register;

/**
 * Base class of every reactive collection.
 *
 * <p>A collection is a {@link Register} whose value is an immutable snapshot maintained by the
 * collection itself. Whole-collection assignment through {@link #setValue} or {@link #exchange}
 * is refused; use the collection's own edit methods.
 *
 * <p>Collections do not allow {@code null} elements, keys or values. Passing {@code null} throws
 * {@link NullPointerException} before anything is recorded or changed. A plain {@link Register} may still hold {@code null}. {@link org.fluorine.Reactor#computed}
 * rejects a collection up front.
 *
 * @param <V> the snapshot type
 */
public abstract class ReactiveCollection<V> extends Register<V> {

    protected ReactiveCollection(V initial, String name) {
        super(initial, name, (a, b) -> a == b);
    }

    /** Accepts (and ignores) the snapshot equality the collections used before; snapshots compare by identity. */
    protected ReactiveCollection(V initial, String name, java.util.function.BiPredicate<? super V, ? super V> ignored) {
        super(initial, name, (a, b) -> a == b);
    }

    /** Refused: a reactive collection's snapshot is maintained by the collection itself. */
    @Override
    public final boolean setValue(V newValue) {
        throw new ReactiveException("A reactive collection's value is read-only; use the collection's own edit methods.");
    }

    /** Refused: a reactive collection's snapshot is maintained by the collection itself. */
    @Override
    public final ExchangeResult<V> exchange(V newValue) {
        throw new ReactiveException("A reactive collection's value is read-only; use the collection's own edit methods.");
    }
}
