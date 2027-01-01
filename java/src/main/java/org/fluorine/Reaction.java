package org.fluorine;

import java.time.Duration;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.Iterator;
import java.util.List;
import java.util.Map;
import java.util.function.Supplier;

/**
 * A unit of reactive work owned by a {@link Reactor} and run on a {@link Scheduler}.
 *
 * <p>While a reaction runs, every {@link Signal} or {@link Register} it reads is recorded as a
 * dependency unless recording is paused via {@link #pause()}.
 */
public final class Reaction implements AutoCloseable {

    private final Reactor reactor;
    private final Scheduler scheduler;
    private final String name;
    private final Runnable action;
    final boolean keepAlive;

    private final Object subLock = new Object();
    private final Map<Signal, Long> subscriptions = new HashMap<>();
    private volatile boolean disposed;
    private long generation;

    // Scheduler-owned fields (guarded by scheduler's lock)
    Timing timing = Timing.UNSCHEDULED;
    Scheduler.QueuedItem heapItem;

    Reaction(Reactor reactor, String name, Runnable action) {
        this.reactor = reactor;
        this.scheduler = reactor.scheduler();
        this.name = name;
        this.action = action;
        this.keepAlive = reactor.keepAlive();
    }

    /** Returns the reaction currently running on this thread, or {@code null}. */
    public static Reaction current() {
        return Ambient.CURRENT_REACTION.get();
    }

    /** Returns {@code true} if a reaction is currently running and recording reads on this thread. */
    public static boolean isRecording() {
        return Ambient.RECORDING_REACTION.get() != null;
    }

    /**
     * Pauses dependency recording for the current reaction run and returns a reentrant
     * {@link PauseScope} that resumes recording when closed.
     *
     * <p>Outside a recording reaction (or when already paused), returns a no-op scope.
     */
    public static PauseScope pause() {
        Reaction rec = Ambient.RECORDING_REACTION.get();
        if (rec == null) {
            return PauseScope.NOOP;
        }
        final long gen = rec.generation;
        Ambient.RECORDING_REACTION.set(null);
        return new PauseScope(() -> {
            if (Ambient.CURRENT_REACTION.get() == rec && rec.generation == gen && !rec.disposed) {
                Ambient.RECORDING_REACTION.set(rec);
            }
        });
    }

    /**
     * Runs {@code action} with dependency recording paused, then restores recording.
     * Does nothing if {@code action} is {@code null}.
     */
    public static void pause(Runnable action) {
        if (action == null) {
            return;
        }
        try (PauseScope ignored = pause()) {
            action.run();
        }
    }

    /**
     * Evaluates {@code action} with dependency recording paused, restores recording,
     * and returns the result. Returns {@code null} if {@code action} is {@code null}.
     */
    public static <T> T pause(Supplier<T> action) {
        if (action == null) {
            return null;
        }
        try (PauseScope ignored = pause()) {
            return action.get();
        }
    }

    /** Returns the optional diagnostic name of this reaction, or {@code null}. */
    public String name() {
        return name;
    }

    /** Returns the scheduler that runs this reaction. */
    public Scheduler scheduler() {
        return scheduler;
    }

    /** Returns {@code true} if this reaction has been disposed. */
    public boolean isDisposed() {
        return disposed;
    }

    /** Queues this reaction to run as soon as possible. */
    public void trigger() {
        if (disposed) {
            return;
        }
        scheduler.requeue(this, Timing.TimingChange.triggerAt(scheduler.now()));
    }

    /** Queues this reaction to run after {@code delayMs} milliseconds (or earlier if already queued sooner). */
    public void trigger(double delayMs) {
        double ms = Timing.normalizeDelay(delayMs);
        if (disposed) {
            return;
        }
        scheduler.requeue(this, Timing.TimingChange.triggerAt(scheduler.now() + ms));
    }

    /** Queues this reaction to run after {@code delay} (or earlier if already queued sooner). */
    public void trigger(Duration delay) {
        trigger(Timing.durationToMillis(delay));
    }

    /** Alias for {@link #trigger(double)}: schedules this reaction to run after {@code delayMs} ms. */
    public void runAfter(double delayMs) {
        trigger(delayMs);
    }

    /** Alias for {@link #trigger(Duration)}: schedules this reaction to run after {@code delay}. */
    public void runAfter(Duration delay) {
        trigger(delay);
    }

    /**
     * Holds any scheduled or future run of this reaction until at least {@code delayMs} ms from now.
     * Does not queue the reaction on its own, but triggers arriving during the hold still count.
     */
    public void runNotBefore(double delayMs) {
        double ms = Timing.normalizeDelay(delayMs);
        if (disposed) {
            return;
        }
        scheduler.requeue(this, Timing.TimingChange.notBefore(scheduler.now() + ms));
    }

    /** Holds any scheduled or future run of this reaction until at least {@code delay} from now. */
    public void runNotBefore(Duration delay) {
        runNotBefore(Timing.durationToMillis(delay));
    }

    /**
     * Combines {@link #runNotBefore(double)} and {@link #trigger(double)}: ensures this reaction
     * runs at or after {@code delayMs} ms from now.
     */
    public void suspend(double delayMs) {
        double ms = Timing.normalizeDelay(delayMs);
        if (disposed) {
            return;
        }
        scheduler.requeue(this, Timing.TimingChange.suspend(scheduler.now() + ms));
    }

    /** Combines {@link #runNotBefore(Duration)} and {@link #trigger(Duration)}. */
    public void suspend(Duration delay) {
        suspend(Timing.durationToMillis(delay));
    }

    /**
     * Disposes this reaction: immediately removes all subscriptions, cancels any queued run,
     * and detaches from its owning {@link Reactor}. Safe to call more than once.
     */
    public void dispose() {
        if (disposed) {
            return;
        }
        disposed = true;
        scheduler.unschedule(this);
        unsubscribeAll();
        reactor.remove(this);
    }

    @Override
    public void close() {
        dispose();
    }

    void subscribe(Signal signal) {
        if (disposed) {
            return;
        }
        boolean added;
        synchronized (subLock) {
            if (disposed) {
                return;
            }
            Long prev = subscriptions.put(signal, generation);
            added = (prev == null);
        }
        if (added) {
            signal.addListener(this);
            // If disposed raced with addListener, clean up immediately.
            if (disposed) {
                signal.removeListener(this);
                synchronized (subLock) {
                    subscriptions.remove(signal);
                }
            }
        }
    }

    private void unsubscribeStale(long gen) {
        List<Signal> stale = null;
        synchronized (subLock) {
            Iterator<Map.Entry<Signal, Long>> it = subscriptions.entrySet().iterator();
            while (it.hasNext()) {
                Map.Entry<Signal, Long> entry = it.next();
                if (entry.getValue() < gen) {
                    if (stale == null) {
                        stale = new ArrayList<>();
                    }
                    stale.add(entry.getKey());
                    it.remove();
                }
            }
        }
        if (stale != null) {
            for (Signal sig : stale) {
                sig.removeListener(this);
            }
        }
    }

    private void unsubscribeAll() {
        List<Signal> all;
        synchronized (subLock) {
            if (subscriptions.isEmpty()) {
                return;
            }
            all = new ArrayList<>(subscriptions.keySet());
            subscriptions.clear();
        }
        for (Signal sig : all) {
            sig.removeListener(this);
        }
    }

    void run() {
        if (disposed) {
            return;
        }
        long gen = ++generation;
        Reaction prevCur = Ambient.CURRENT_REACTION.get();
        Reaction prevRec = Ambient.RECORDING_REACTION.get();
        Ambient.CURRENT_REACTION.set(this);
        Ambient.RECORDING_REACTION.set(this);
        try {
            Reactive.safeInvoke(action);
        } finally {
            Ambient.RECORDING_REACTION.set(prevRec);
            Ambient.CURRENT_REACTION.set(prevCur);
            if (disposed) {
                unsubscribeAll();
            } else {
                unsubscribeStale(gen);
            }
        }
    }

    void nestedRun(boolean alreadyOuter) {
        if (disposed) {
            return;
        }
        if (!alreadyOuter) {
            run();
            return;
        }
        Reaction prevCur = Ambient.CURRENT_REACTION.get();
        Reaction prevRec = Ambient.RECORDING_REACTION.get();
        Ambient.CURRENT_REACTION.set(this);
        Ambient.RECORDING_REACTION.set(this);
        try {
            Reactive.safeInvoke(action);
        } finally {
            Ambient.RECORDING_REACTION.set(prevRec);
            Ambient.CURRENT_REACTION.set(prevCur);
        }
    }

    @Override
    public String toString() {
        return name != null ? "Reaction(" + name + ")" : "Reaction";
    }
}
