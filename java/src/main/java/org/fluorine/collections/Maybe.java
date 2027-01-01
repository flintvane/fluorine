package org.fluorine.collections;

import java.util.NoSuchElementException;
import java.util.Objects;
import java.util.function.Consumer;

/**
 * The result of a lookup that may find nothing, such as {@code tryGet}, {@code tryPeek} or
 * {@code tryPopFront}.
 *
 * <p>Unlike {@link java.util.Optional}, a {@code Maybe} can carry a stored {@code null}:
 * {@link #isPresent()} says whether a value or element was found, and {@link #value()} is what was
 * found, which may be {@code null}. A missing result is {@link #empty()}.
 *
 * @param <T> the value type
 */
public final class Maybe<T> {

    private static final Maybe<?> EMPTY = new Maybe<>(false, null);

    private final boolean present;
    private final T value;

    private Maybe(boolean present, T value) {
        this.present = present;
        this.value = value;
    }

    /** Returns a result that found {@code value}, which may be {@code null}. */
    @SuppressWarnings("unchecked")
    public static <T> Maybe<T> of(T value) {
        return value == null ? (Maybe<T>) EMPTY_PRESENT_NULL : new Maybe<>(true, value);
    }

    private static final Maybe<?> EMPTY_PRESENT_NULL = new Maybe<>(true, null);

    /** Returns the result that found nothing. */
    @SuppressWarnings("unchecked")
    public static <T> Maybe<T> empty() {
        return (Maybe<T>) EMPTY;
    }

    /** Returns {@code true} if a value or element was found, even when it is {@code null}. */
    public boolean isPresent() {
        return present;
    }

    /** Returns {@code true} if nothing was found. */
    public boolean isEmpty() {
        return !present;
    }

    /**
     * Returns the value or element that was found, which may be {@code null}.
     *
     * @throws NoSuchElementException if nothing was found
     */
    public T value() {
        if (!present) {
            throw new NoSuchElementException("No value");
        }
        return value;
    }

    /** Returns the value that was found, or {@code other} if nothing was found. */
    public T orElse(T other) {
        return present ? value : other;
    }

    /** Runs {@code action} with the found value if there is one. */
    public void ifPresent(Consumer<? super T> action) {
        if (present) {
            action.accept(value);
        }
    }

    @Override
    public boolean equals(Object obj) {
        if (this == obj) {
            return true;
        }
        if (!(obj instanceof Maybe<?> other)) {
            return false;
        }
        return present == other.present && Objects.equals(value, other.value);
    }

    @Override
    public int hashCode() {
        return present ? Objects.hashCode(value) + 1 : 0;
    }

    @Override
    public String toString() {
        return present ? "Maybe[" + value + "]" : "Maybe.empty";
    }
}
