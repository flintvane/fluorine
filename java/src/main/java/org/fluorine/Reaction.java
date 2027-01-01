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
        return Ambient.recordingReaction() != null;
    }

    /**
     * Pauses dependency recording for the current reaction run and returns a reentrant
     * {@link PauseScope} that resumes recording when closed.
     *
     * <p>Outside a recording reaction (or when already paused), returns a no-op scope.
     */
    public static PauseScope pause() {
        Ambient.RunToken token = Ambient.recordingToken();
        if (token == null) {
            return PauseScope.NOOP;
        }
        Reaction rec = token.reaction;
        final long gen = rec.generation;
        Ambient.RECORDING_RUN.set(null);
        return new PauseScope(() -> {
            if (Ambient.CURRENT_REACTION.get() == rec && rec.generation == gen && !rec.disposed
                    && token.active) {
                Ambient.RECORDING_RUN.set(token);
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

    /**
     * Schedules the currently running reaction to run again after {@code delayMs} milliseconds.
     * Does nothing when called outside a reaction.
     */
    public static void runAfter(double delayMs) {
        double ms = Timing.normalizeDelay(delayMs);
        Reaction current = Ambient.CURRENT_REACTION.get();
        if (current == null) {
            return;
        }
        current.trigger(ms);
    }

    /** Schedules the currently running reaction to run again after {@code delay}. Does nothing outside a reaction. */
    public static void runAfter(Duration delay) {
        runAfter(Timing.durationToMillis(delay));
    }

    /**
     * Holds the currently running reaction from running again until at least {@code delayMs}
     * milliseconds from now. Does not queue a run by itself; a trigger during the hold still counts.
     * Does nothing when called outside a reaction.
     */
    public static void runNotBefore(double delayMs) {
        double ms = Timing.normalizeDelay(delayMs);
        Reaction current = Ambient.CURRENT_REACTION.get();
        if (current == null || current.disposed) {
            return;
        }
        current.scheduler.requeue(current, Timing.TimingChange.suspend(current.scheduler.now() + ms));
    }

    /** Holds the currently running reaction until at least {@code delay} from now. Does nothing outside a reaction. */
    public static void runNotBefore(Duration delay) {
        runNotBefore(Timing.durationToMillis(delay));
    }

    /**
     * Suspends this reaction for {@code delayMs} milliseconds. While suspended, the scheduler does
     * not run it, whether or not it is queued; it stays subscribed as usual. Suspending does not
     * queue a run: when the suspension ends, a reaction that is queued runs once, and a reaction
     * that is not queued does not run. A new suspension ends at the later of its own end and the
     * end of the current suspension.
     */
    public void suspend(double delayMs) {
        double ms = Timing.normalizeDelay(delayMs);
        if (disposed) {
            return;
        }
        scheduler.requeue(this, Timing.TimingChange.suspend(scheduler.now() + ms));
    }

    /** Suspends this reaction for {@code delay} without queueing a run by itself. */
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
        Ambient.RunToken prevRec = Ambient.RECORDING_RUN.get();
        Ambient.RunToken token = new Ambient.RunToken(this);
        Ambient.CURRENT_REACTION.set(this);
        Ambient.RECORDING_RUN.set(token);
        try {
            Reactive.safeInvoke(action);
        } finally {
            token.active = false;
            Ambient.RECORDING_RUN.set(prevRec);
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
        Ambient.RunToken prevRec = Ambient.RECORDING_RUN.get();
        Ambient.RunToken token = new Ambient.RunToken(this);
        Ambient.CURRENT_REACTION.set(this);
        Ambient.RECORDING_RUN.set(token);
        try {
            Reactive.safeInvoke(action);
        } finally {
            token.active = false;
            Ambient.RECORDING_RUN.set(prevRec);
            Ambient.CURRENT_REACTION.set(prevCur);
        }
    }

    @Override
    public String toString() {
        return name != null ? "Reaction(" + name + ")" : "Reaction";
    }
}
