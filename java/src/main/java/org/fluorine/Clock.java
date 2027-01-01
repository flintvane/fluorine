package org.fluorine;

/**
 * Minimal monotonic clock interface used by {@link Scheduler}.
 *
 * <p>Timestamps and durations are expressed in milliseconds as finite {@code double} values.
 */
@FunctionalInterface
public interface Clock {

    /**
     * Returns the current monotonic time in milliseconds.
     *
     * @return monotonic time in milliseconds
     */
    double now();
}
