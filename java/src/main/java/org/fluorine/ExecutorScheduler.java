package org.fluorine;

import java.util.Objects;
import java.util.concurrent.Executor;
import java.util.concurrent.Executors;
import java.util.concurrent.ScheduledExecutorService;
import java.util.concurrent.ScheduledFuture;
import java.util.concurrent.TimeUnit;

/**
 * A {@link Scheduler} that dispatches turns onto a caller-supplied single-threaded
 * {@link Executor} (for example {@code Executors.newSingleThreadExecutor()} or
 * {@code SwingUtilities::invokeLater}).
 *
 * <p>Delayed work is timed via a shared daemon {@link ScheduledExecutorService} and
 * dispatched back onto the supplied {@link Executor} when due.
 */
public final class ExecutorScheduler extends Scheduler {

    private static final ScheduledExecutorService DELAY_TIMER =
        Executors.newSingleThreadScheduledExecutor(r -> {
            Thread t = new Thread(r, "fluorine-executor-timer");
            t.setDaemon(true);
            return t;
        });

    private final Executor executor;
    private boolean turnScheduled;
    private ScheduledFuture<?> delayedFuture;
    private double delayedDue = Timing.INF;

    /** Creates an {@code ExecutorScheduler} backed by {@code executor}. */
    public ExecutorScheduler(Executor executor) {
        this(null, executor, DEFAULT_MAX_BATCH_MILLIS, DEFAULT_MAX_BATCH_ITEMS);
    }

    /** Creates a named {@code ExecutorScheduler} backed by {@code executor}. */
    public ExecutorScheduler(String name, Executor executor) {
        this(name, executor, DEFAULT_MAX_BATCH_MILLIS, DEFAULT_MAX_BATCH_ITEMS);
    }

    /** Creates an {@code ExecutorScheduler} with custom batch limits. */
    public ExecutorScheduler(String name, Executor executor, double maxBatchMillis, int maxBatchItems) {
        super(name, RealClock.INSTANCE, maxBatchMillis, maxBatchItems);
        this.executor = Objects.requireNonNull(executor, "executor");
    }

    @Override
    protected boolean shouldUseThread() {
        return false;
    }

    @Override
    protected boolean supportsBlockingRun() {
        return true;
    }

    @Override
    protected void notifyWork() {
        // Caller holds lock
        if (isFinished()) {
            return;
        }
        if (isFinishing()) {
            cancelDelayed();
            if (!turnScheduled) {
                turnScheduled = true;
                executor.execute(this::runTurn);
            }
            return;
        }
        if (!hasPendingWork()) {
            cancelDelayed();
            return;
        }
        double nextDue = nextDueTime();
        double now = now();
        if (nextDue <= now) {
            cancelDelayed();
            if (!turnScheduled) {
                turnScheduled = true;
                executor.execute(this::runTurn);
            }
        } else if (!turnScheduled) {
            if (delayedFuture != null && delayedDue <= nextDue) {
                return;
            }
            cancelDelayed();
            long delayNanos = Math.max(1L, (long) Math.ceil((nextDue - now) * 1_000_000.0));
            delayedDue = nextDue;
            delayedFuture = DELAY_TIMER.schedule(() -> {
                lock.lock();
                try {
                    delayedFuture = null;
                    delayedDue = Timing.INF;
                    if (!turnScheduled && !isFinished()) {
                        turnScheduled = true;
                        executor.execute(this::runTurn);
                    }
                } finally {
                    lock.unlock();
                }
            }, delayNanos, TimeUnit.NANOSECONDS);
        }
    }

    private void cancelDelayed() {
        if (delayedFuture != null) {
            delayedFuture.cancel(false);
            delayedFuture = null;
            delayedDue = Timing.INF;
        }
    }

    private void runTurn() {
        lock.lock();
        try {
            turnScheduled = false;
        } finally {
            lock.unlock();
        }

        if (runBatch(false)) {
            return;
        }

        lock.lock();
        try {
            if (!isFinished() && (isFinishing() || hasPendingWork())) {
                notifyWork();
            }
        } finally {
            lock.unlock();
        }
    }
}
