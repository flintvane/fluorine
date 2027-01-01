package org.fluorine;

import java.time.Duration;
import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.Deque;
import java.util.List;
import java.util.Objects;

/**
 * A deterministic {@link Clock} whose time moves only when tests advance it.
 *
 * <p>When passed to a {@link Scheduler}, the scheduler does not spawn a worker thread;
 * instead it schedules turns through {@link #queueMicrotask(Runnable)} and
 * {@link #setTimeout(Runnable, double)}.
 *
 * <ul>
 *   <li>{@link #flush()} runs queued microtasks without firing timers.</li>
 *   <li>{@link #drain()} runs microtasks and every timer due at or before {@link #now()}.</li>
 *   <li>{@link #advance(double)} moves time forward and runs everything that comes due in order.</li>
 * </ul>
 */
public final class FakeClock implements Clock {

    private static final int MAX_STEPS = 100_000;

    private static final class TimerEntry {
        final long id;
        final double due;
        final Runnable fn;
        boolean cancelled;

        TimerEntry(long id, double due, Runnable fn) {
            this.id = id;
            this.due = due;
            this.fn = fn;
        }
    }

    private double time;
    private final Deque<Runnable> microtasks = new ArrayDeque<>();
    private final List<TimerEntry> timers = new ArrayList<>();
    private long nextId = 1;

    /** Creates a fake clock starting at {@code 0.0} ms. */
    public FakeClock() {
        this(0.0);
    }

    /**
     * Creates a fake clock starting at {@code startMs} milliseconds.
     *
     * @param startMs initial monotonic timestamp (must be finite)
     */
    public FakeClock(double startMs) {
        if (!Double.isFinite(startMs)) {
            throw new IllegalArgumentException("startMs must be a finite number");
        }
        this.time = startMs;
    }

    @Override
    public synchronized double now() {
        return time;
    }

    /** Returns the current fake time in milliseconds. */
    public synchronized double time() {
        return time;
    }

    /** Queues a callback to run on the next {@link #flush()} or {@link #drain()}. */
    public synchronized void queueMicrotask(Runnable fn) {
        Objects.requireNonNull(fn, "fn");
        microtasks.addLast(fn);
    }

    /** Schedules {@code fn} to run after {@code delayMs} milliseconds. */
    public synchronized long setTimeout(Runnable fn, double delayMs) {
        Objects.requireNonNull(fn, "fn");
        double ms = validateNonNegative(delayMs);
        long id = nextId++;
        timers.add(new TimerEntry(id, time + ms, fn));
        return id;
    }

    /** Schedules {@code fn} to run after {@code delay}. */
    public long setTimeout(Runnable fn, Duration delay) {
        return setTimeout(fn, Timing.durationToMillis(delay));
    }

    /** Cancels a previously scheduled timer by its id. */
    public synchronized void clearTimeout(long timerId) {
        for (TimerEntry entry : timers) {
            if (entry.id == timerId) {
                entry.cancelled = true;
                return;
            }
        }
    }

    /** Runs all queued microtasks (including microtasks they queue). Does not fire timers. */
    public void flush() {
        int steps = 0;
        while (true) {
            Runnable fn;
            synchronized (this) {
                fn = microtasks.pollFirst();
            }
            if (fn == null) {
                return;
            }
            if (++steps > MAX_STEPS) {
                throw new IllegalStateException("FakeClock microtasks did not settle");
            }
            fn.run();
        }
    }

    /** Runs every microtask and every timer due at or before {@link #now()}. */
    public void drain() {
        double limit;
        synchronized (this) {
            limit = time;
        }
        settle(limit);
        compact();
    }

    /** Advances time by {@code millis} and runs everything that comes due in due order. */
    public void advance(double millis) {
        double ms = validateNonNegative(millis);
        double target;
        synchronized (this) {
            target = time + ms;
        }
        settle(target);
        synchronized (this) {
            time = target;
        }
        compact();
    }

    /** Advances time by {@code duration} and runs everything that comes due in due order. */
    public void advance(Duration duration) {
        advance(Timing.durationToMillis(duration));
    }

    private void settle(double limit) {
        int steps = 0;
        while (true) {
            if (++steps > MAX_STEPS) {
                throw new IllegalStateException("FakeClock did not settle (possible reaction cycle)");
            }
            Runnable micro;
            synchronized (this) {
                micro = microtasks.pollFirst();
            }
            if (micro != null) {
                micro.run();
                continue;
            }
            TimerEntry timer;
            synchronized (this) {
                timer = takeDue(limit);
                if (timer == null) {
                    return;
                }
                if (timer.due > time) {
                    time = timer.due;
                }
            }
            timer.fn.run();
        }
    }

    private TimerEntry takeDue(double limit) {
        int bestIdx = -1;
        TimerEntry best = null;
        for (int i = 0; i < timers.size(); i++) {
            TimerEntry t = timers.get(i);
            if (t.cancelled || t.due > limit) {
                continue;
            }
            if (best == null || t.due < best.due || (t.due == best.due && t.id < best.id)) {
                best = t;
                bestIdx = i;
            }
        }
        if (best == null) {
            return null;
        }
        timers.remove(bestIdx);
        return best;
    }

    private synchronized void compact() {
        timers.removeIf(t -> t.cancelled);
    }

    private static double validateNonNegative(double ms) {
        if (!Double.isFinite(ms) || ms < 0.0) {
            throw new IllegalArgumentException("delay must be a non-negative finite number");
        }
        return ms;
    }
}
