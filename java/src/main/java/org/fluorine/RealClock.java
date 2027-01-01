package org.fluorine;

/**
 * Real monotonic clock backed by {@link System#nanoTime()}, returning milliseconds
 * elapsed since the clock class was initialized.
 */
public final class RealClock implements Clock {

    private static final long ORIGIN_NANOS = System.nanoTime();

    /** Shared singleton real clock instance. */
    public static final RealClock INSTANCE = new RealClock();

    private RealClock() {}

    @Override
    public double now() {
        return (System.nanoTime() - ORIGIN_NANOS) / 1_000_000.0;
    }
}
