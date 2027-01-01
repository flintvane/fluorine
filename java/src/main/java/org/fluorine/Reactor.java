package org.fluorine;

import java.time.Duration;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Objects;
import java.util.Set;
import java.util.function.BooleanSupplier;
import java.util.function.Supplier;

/**
 * Owns a group of {@link Reaction} instances on a single {@link Scheduler}.
 *
 * <p>Disposing a reactor disposes all of its reactions and detaches it from its scheduler.
 * Passing {@code keepAlive = false} creates a weak reactor: the scheduler holds it via a
 * {@link java.lang.ref.WeakReference}, and queued runs of its reactions, immediate or timed, do
 * not keep it alive. A weak reactor lives only through its owner and the registers its reactions
 * read: while your code holds the reactor, or while a reaction of it is subscribed to a register
 * or signal that is still reachable, that register holds the reaction, and the reaction holds its
 * reactor. It can be collected, without being disposed, once nothing references it and the
 * registers its reactions read are gone.
 */
public final class Reactor implements AutoCloseable {

    private final Scheduler scheduler;
    private final boolean keepAlive;
    private final Object lock = new Object();
    private final Set<Reaction> reactions = new HashSet<>();
    private volatile boolean disposed;

    /**
     * Creates a keep-alive reactor using {@link Scheduler#current()}, falling back to
     * {@link Scheduler#getDefault()}.
     *
     * @throws ReactiveException if neither a current nor a default scheduler is available
     */
    public Reactor() {
        this(resolveAmbientOrDefault(), true);
    }

    /**
     * Creates a reactor using {@link Scheduler#current()}, falling back to {@link Scheduler#getDefault()}.
     *
     * @param keepAlive {@code false} to hold this reactor weakly in the scheduler; it then lives
     *                  only through its owner and the registers its reactions read
     * @throws ReactiveException if neither a current nor a default scheduler is available
     */
    public Reactor(boolean keepAlive) {
        this(resolveAmbientOrDefault(), keepAlive);
    }

    /**
     * Creates a keep-alive reactor on {@code scheduler}, falling back to {@link Scheduler#getDefault()}
     * when {@code scheduler} is {@code null}.
     *
     * @throws ReactiveException if both {@code scheduler} and {@link Scheduler#getDefault()} are {@code null}
     */
    public Reactor(Scheduler scheduler) {
        this(scheduler, true);
    }

    /**
     * Creates a reactor on {@code scheduler}, falling back to {@link Scheduler#getDefault()}
     * when {@code scheduler} is {@code null}.
     *
     * @param scheduler target scheduler, or {@code null} to use {@link Scheduler#getDefault()}
     * @param keepAlive {@code false} to hold this reactor weakly in the scheduler; it then lives
     *                  only through its owner and the registers its reactions read
     * @throws ReactiveException if no scheduler is available
     */
    public Reactor(Scheduler scheduler, boolean keepAlive) {
        Scheduler resolved = scheduler != null ? scheduler : Scheduler.getDefault();
        if (resolved == null) {
            throw new ReactiveException("A reactor requires a scheduler.");
        }
        this.scheduler = resolved;
        this.keepAlive = keepAlive;
        if (!this.scheduler.tryAddReactor(this)) {
            this.disposed = true;
        }
    }

    private static Scheduler resolveAmbientOrDefault() {
        Scheduler cur = Ambient.CURRENT_SCHEDULER.get();
        return cur != null ? cur : Scheduler.getDefault();
    }

    /** Returns the scheduler that runs this reactor's reactions. */
    public Scheduler scheduler() {
        return scheduler;
    }

    /** Returns {@code true} if the scheduler holds a strong reference to this reactor. */
    public boolean keepAlive() {
        return keepAlive;
    }

    /** Returns {@code true} if this reactor has been disposed. */
    public boolean isDisposed() {
        return disposed;
    }

    /** Queues {@code action} on this reactor's scheduler. Does nothing on a disposed reactor. */
    public void queue(Runnable action) {
        queue(action, 0.0);
    }

    /**
     * Queues {@code action} on this reactor's scheduler after {@code delayMs} milliseconds.
     * Does nothing on a disposed reactor.
     */
    public void queue(Runnable action, double delayMs) {
        if (disposed) {
            return;
        }
        scheduler.queue(action, delayMs);
    }

    /**
     * Queues {@code action} on this reactor's scheduler after {@code delay}.
     * Does nothing on a disposed reactor.
     */
    public void queue(Runnable action, Duration delay) {
        queue(action, Timing.durationToMillis(delay));
    }

    /** Runs {@code action} on this reactor's scheduler and returns its result. */
    public <T> T run(Supplier<T> action) {
        return scheduler.run(action);
    }

    /** Runs {@code action} on this reactor's scheduler. */
    public void run(Runnable action) {
        scheduler.run(action);
    }

    /**
     * Creates a reaction owned by this reactor and queues its first run.
     * Returns {@code null} if this reactor is disposed or its scheduler is shutting down.
     */
    public Reaction add(Runnable action) {
        return add((String) null, action);
    }

    /**
     * Creates a named reaction owned by this reactor and queues its first run.
     * Returns {@code null} if this reactor is disposed or its scheduler is shutting down.
     */
    public Reaction add(String name, Runnable action) {
        Reaction reaction;
        synchronized (lock) {
            if (disposed || scheduler.isFinishing()) {
                return null;
            }
            Runnable fn = action != null ? action : () -> {};
            reaction = new Reaction(this, name, fn);
            reactions.add(reaction);
        }
        reaction.trigger();
        return reaction;
    }

    /**
     * Keeps {@code target} equal to the value returned by {@code fn}.
     * The first run is queued; readers of {@code target} run only when the result changes.
     */
    public <T> Reaction computed(Register<T> target, Supplier<T> fn) {
        return computed(target, fn, false, null);
    }

    /**
     * Keeps {@code target} equal to the value returned by {@code fn}.
     * When {@code disposeOld} is {@code true} and a replaced value implements {@link AutoCloseable},
     * its {@code close()} method is called after the new value is stored.
     */
    public <T> Reaction computed(Register<T> target, Supplier<T> fn, boolean disposeOld) {
        return computed(target, fn, disposeOld, null);
    }

    /**
     * Keeps {@code target} equal to the value returned by {@code fn}, with optional disposal
     * of replaced {@link AutoCloseable} values and optional reaction name.
     */
    public <T> Reaction computed(Register<T> target, Supplier<T> fn, boolean disposeOld, String name) {
        if (target == null) {
            throw new ReactiveException("computed requires a Register");
        }
        if (target instanceof org.fluorine.collections.ReactiveCollection) {
            throw new ReactiveException(
                "computed requires a plain Register; a reactive collection has a read-only value");
        }
        return add(name, () -> {
            T result = fn != null ? fn.get() : null;
            if (!disposeOld) {
                target.setValue(result);
                return;
            }
            Register.ExchangeResult<T> res = target.exchange(result);
            if (res.changed() && res.oldValue() instanceof AutoCloseable closeable) {
                try {
                    closeable.close();
                } catch (Exception e) {
                    Reactive.report(e);
                }
            }
        });
    }

    /**
     * Waits until {@code condition} returns {@code true}, then runs {@code action} once and
     * disposes the wait.
     *
     * <p>The first check is always queued (never inline). Before {@code action} runs, the waiting
     * reaction is disposed so later changes never re-run it, and {@code action} runs paused.
     */
    public void when(BooleanSupplier condition, Runnable action) {
        when(condition, action, null);
    }

    /**
     * Named variant of {@link #when(BooleanSupplier, Runnable)}.
     */
    public void when(BooleanSupplier condition, Runnable action, String name) {
        Objects.requireNonNull(condition, "condition");
        add(name, () -> {
            if (!condition.getAsBoolean()) {
                return;
            }
            // The running reaction is this wait. Using Reaction.current() rather than a reference
            // filled in after add() returns avoids a race: on a threaded scheduler the first check
            // can run before add() has returned.
            Reaction self = Reaction.current();
            if (self != null) {
                self.dispose();
            }
            if (action != null) {
                Reaction.pause(action);
            }
        });
    }

    /** Disposes every reaction owned by this reactor. The reactor itself remains usable. */
    public void clear() {
        List<Reaction> snapshot;
        synchronized (lock) {
            snapshot = new ArrayList<>(reactions);
        }
        for (Reaction r : snapshot) {
            r.dispose();
        }
    }

    /** Disposes every reaction and detaches this reactor from its scheduler. */
    public void dispose() {
        disposeCore(false);
    }

    @Override
    public void close() {
        dispose();
    }

    void disposeFromShutdown() {
        disposeCore(true);
    }

    private void disposeCore(boolean fromShutdown) {
        List<Reaction> snapshot;
        synchronized (lock) {
            if (disposed && !fromShutdown) {
                return;
            }
            disposed = true;
            snapshot = new ArrayList<>(reactions);
            reactions.clear();
        }
        for (Reaction r : snapshot) {
            r.dispose();
        }
        scheduler.removeReactor(this);
    }

    void remove(Reaction reaction) {
        synchronized (lock) {
            reactions.remove(reaction);
        }
    }
}
