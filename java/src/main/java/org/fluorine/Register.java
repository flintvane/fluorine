package org.fluorine;

import java.util.Objects;
import java.util.concurrent.locks.ReentrantLock;
import java.util.function.BiPredicate;

/**
 * One reactive value and the reactions that have read it.
 *
 * <p>Default equality is {@link Objects#equals(Object, Object)}. In Java,
 * {@code Double.valueOf(Double.NaN).equals(Double.valueOf(Double.NaN))} is {@code true}
 * and {@code Double.valueOf(-0.0).equals(Double.valueOf(0.0))} is {@code false}, so writing
 * {@code NaN} over {@code NaN} does not spuriously retrigger reactions.
 *
 * <p>Pass a custom {@link BiPredicate} for domain-specific value equality.
 *
 * @param <T> the stored value type
 */
public class Register<T> extends Signal {

    /**
     * Result of {@link #exchange(Object)}: whether the value changed and the previous value.
     *
     * @param changed {@code true} if the new value differed and was stored
     * @param oldValue the previous value stored in the register
     * @param <T> value type
     */
    public record ExchangeResult<T>(boolean changed, T oldValue) {}

    private T value;
    private final BiPredicate<T, T> equalsFn;
    private final ReentrantLock valueLock = new ReentrantLock();

    /** Creates a register initialized to {@code null} with default equality. */
    public Register() {
        this(null, null, null);
    }

    /** Creates a register with an initial value and default equality. */
    public Register(T initial) {
        this(initial, null, null);
    }

    /** Creates a named register with an initial value and default equality. */
    public Register(T initial, String name) {
        this(initial, name, null);
    }

    /** Creates a register with an initial value and custom equality predicate. */
    public Register(T initial, BiPredicate<T, T> equals) {
        this(initial, null, equals);
    }

    /** Creates a named register with an initial value and optional custom equality predicate. */
    public Register(T initial, String name, BiPredicate<T, T> equals) {
        super(name);
        this.value = initial;
        this.equalsFn = equals != null ? equals : Objects::equals;
    }

    /**
     * Returns the current value, subscribing the active recording reaction if any.
     */
    public T value() {
        recordRead();
        valueLock.lock();
        try {
            return value;
        } finally {
            valueLock.unlock();
        }
    }

    /**
     * Returns the current value without recording a read. Used by reactive collections
     * while they are being constructed.
     */
    protected final T peekValue() {
        valueLock.lock();
        try {
            return value;
        } finally {
            valueLock.unlock();
        }
    }

    /**
     * Alias for {@link #value()}.
     */
    public T getValue() {
        return value();
    }

    /**
     * Writes {@code newValue} without recording a read. Triggers readers only when
     * the value differs according to this register's equality predicate.
     *
     * @return {@code true} if the value changed and was stored
     */
    public boolean setValue(T newValue) {
        return write(newValue).changed();
    }

    /**
     * Writes {@code newValue} without recording a read and returns whether it changed
     * along with the previous value.
     */
    public ExchangeResult<T> exchange(T newValue) {
        return write(newValue);
    }

    /**
     * Stores {@code newValue} as an internal publication (used by reactive collections to
     * publish a new snapshot). Not part of the public API.
     */
    protected final boolean publishValue(T newValue) {
        return write(newValue).changed();
    }

    private ExchangeResult<T> write(T newValue) {
        T snapshot;
        valueLock.lock();
        try {
            snapshot = this.value;
            if (equalsFn.test(newValue, snapshot)) {
                return new ExchangeResult<>(false, snapshot);
            }
            this.value = newValue;
        } finally {
            valueLock.unlock();
        }
        triggerReactions();
        return new ExchangeResult<>(true, snapshot);
    }
}
