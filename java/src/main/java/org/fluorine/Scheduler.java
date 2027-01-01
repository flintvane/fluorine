package org.fluorine;

import java.lang.ref.ReferenceQueue;
import java.lang.ref.WeakReference;
import java.time.Duration;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Set;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicReference;
import java.util.concurrent.locks.Condition;
import java.util.concurrent.locks.ReentrantLock;
import java.util.function.Supplier;

/**
 * Runs reactions and queued actions one at a time in due-time / FIFO order.
 *
 * <p>With the default {@link RealClock}, each {@code Scheduler} owns one dedicated daemon worker
 * thread (matching C# {@code ThreadScheduler} semantics), supporting blocking {@link #run(Supplier)}
 * across threads.
 *
 * <p>When given a {@link FakeClock} (directly or via {@link #setClock(Clock)}), no OS thread is
 * spawned; turns are driven deterministically by the fake clock's {@code flush}, {@code drain},
 * and {@code advance} methods.
 *
 * <p>Due items are drained in batches bounded by {@code maxBatchItems} (default 64) and
 * {@code maxBatchMillis} (default 8.0 ms), yielding between batches so self-retriggering
 * reactions cannot starve other work.
 */
public class Scheduler {

    /** Default maximum number of items executed in one batch before yielding. */
    public static final int DEFAULT_MAX_BATCH_ITEMS = 64;
    /** Default maximum batch duration in milliseconds before yielding. */
    public static final double DEFAULT_MAX_BATCH_MILLIS = 8.0;

    private static volatile Scheduler defaultScheduler;
    private static volatile Clock defaultClock;

    static final class QueuedItem {
        double due;
        final long sequence;
        int heapIndex = -1;
        final Runnable action;
        final Runnable onDrop;
        final Reaction reaction;
        final WeakReference<Reaction> reactionWeak;

        QueuedItem(double due, long sequence, Runnable action, Runnable onDrop) {
            this.due = due;
            this.sequence = sequence;
            this.action = action;
            this.onDrop = onDrop;
            this.reaction = null;
            this.reactionWeak = null;
        }

        QueuedItem(double due, long sequence, Reaction reaction, boolean keepAlive) {
            this.due = due;
            this.sequence = sequence;
            this.action = null;
            this.onDrop = null;
            if (keepAlive) {
                this.reaction = reaction;
                this.reactionWeak = null;
            } else {
                this.reaction = null;
                this.reactionWeak = new WeakReference<>(reaction);
            }
        }

        Reaction getReaction() {
            if (reaction != null) {
                return reaction;
            }
            return reactionWeak != null ? reactionWeak.get() : null;
        }
    }

    private static boolean less(QueuedItem a, QueuedItem b) {
        if (a.due != b.due) {
            return a.due < b.due;
        }
        return a.sequence < b.sequence;
    }

    private final String name;
    final Clock clock;
    private final double maxBatchMillis;
    private final int maxBatchItems;

    final ReentrantLock lock = new ReentrantLock();
    private final Condition workAvailable = lock.newCondition();
    private long microGen;
    private volatile boolean finishing;
    private volatile boolean finished;
    private final CountDownLatch finishedLatch = new CountDownLatch(1);

    private final List<QueuedItem> heap = new ArrayList<>();
    private long nextSequence;
    private final Set<Reactor> reactors = new HashSet<>();
    private final Set<WeakReference<Reactor>> weakReactors = new HashSet<>();
    private final ReferenceQueue<Reactor> weakReactorQueue = new ReferenceQueue<>();
    private final Set<Reaction> outers = new HashSet<>();

    // FakeClock scheduling state (guarded by lock)
    private String posted; // null | "micro" | "timer"
    private Long timerId;
    private Double timerDue;

    private final boolean usesThread;
    private final Thread thread;

    /** Creates an unnamed scheduler using the default clock and batch limits. */
    public Scheduler() {
        this(null, null, DEFAULT_MAX_BATCH_MILLIS, DEFAULT_MAX_BATCH_ITEMS);
    }

    /** Creates a named scheduler using the default clock and batch limits. */
    public Scheduler(String name) {
        this(name, null, DEFAULT_MAX_BATCH_MILLIS, DEFAULT_MAX_BATCH_ITEMS);
    }

    /** Creates a scheduler using an explicit clock. */
    public Scheduler(Clock clock) {
        this(null, clock, DEFAULT_MAX_BATCH_MILLIS, DEFAULT_MAX_BATCH_ITEMS);
    }

    /** Creates a named scheduler using an explicit clock. */
    public Scheduler(String name, Clock clock) {
        this(name, clock, DEFAULT_MAX_BATCH_MILLIS, DEFAULT_MAX_BATCH_ITEMS);
    }

    /**
     * Creates a scheduler with full configuration.
     *
     * @param name optional non-blank diagnostic name, or {@code null}
     * @param clock explicit clock, or {@code null} to use {@link #setClock(Clock)} / {@link RealClock#INSTANCE}
     * @param maxBatchMillis maximum milliseconds per turn before yielding (non-negative finite)
     * @param maxBatchItems maximum items per turn before yielding (&gt;= 1)
     */
    public Scheduler(String name, Clock clock, double maxBatchMillis, int maxBatchItems) {
        if (name != null && name.trim().isEmpty()) {
            throw new ReactiveException("name cannot be empty");
        }
        if (!Double.isFinite(maxBatchMillis) || maxBatchMillis < 0.0) {
            throw new ReactiveException("maxBatchMillis must be a non-negative finite number");
        }
        if (maxBatchItems < 1) {
            throw new ReactiveException("maxBatchItems must be a positive integer");
        }
        this.name = name;
        Clock fallback = defaultClock != null ? defaultClock : RealClock.INSTANCE;
        this.clock = clock != null ? clock : fallback;
        this.maxBatchMillis = maxBatchMillis;
        this.maxBatchItems = maxBatchItems;
        this.usesThread = shouldUseThread();

        Registry.register(this);

        if (this.usesThread) {
            String threadName = "fluorine-" + (name != null ? name : "scheduler");
            Thread t = new Thread(this::threadLoop, threadName);
            t.setDaemon(true);
            this.thread = t;
            t.start();
        } else {
            this.thread = null;
        }
    }

    /**
     * Hook for subclasses (such as {@link ExecutorScheduler}) to disable spawning a dedicated thread.
     */
    protected boolean shouldUseThread() {
        return !(clock instanceof FakeClock);
    }

    boolean usesThread() {
        return usesThread;
    }

    /** Returns true if cross-thread run() should block on the scheduler queue. */
    protected boolean supportsBlockingRun() {
        return usesThread;
    }

    /** Returns the scheduler running on the current thread, or {@code null}. */
    public static Scheduler current() {
        return Ambient.CURRENT_SCHEDULER.get();
    }

    /** Returns the fallback default scheduler, or {@code null}. */
    public static Scheduler getDefault() {
        return defaultScheduler;
    }

    /** Sets the fallback default scheduler used when a reactor is created without an explicit scheduler. */
    public static void setDefault(Scheduler scheduler) {
        defaultScheduler = scheduler;
    }

    /** Sets the default clock for newly created schedulers and {@link #now()}. */
    public static void setClock(Clock clock) {
        defaultClock = clock;
    }

    /** Returns the current monotonic time in milliseconds on the default clock. */
    public static double currentNow() {
        Clock clk = defaultClock != null ? defaultClock : RealClock.INSTANCE;
        return clk.now();
    }

    /** Returns the optional diagnostic name of this scheduler, or {@code null}. */
    public String name() {
        return name;
    }

    /** Returns the current time in milliseconds on this scheduler's clock. */
    public double now() {
        return clock.now();
    }

    /** Returns {@code true} once {@link #shutdown()} has been requested. */
    public boolean isFinishing() {
        return finishing;
    }

    /** Returns {@code true} once shutdown has finished disposing all reactors. */
    public boolean isFinished() {
        return finished;
    }

    /** Blocks until this scheduler has finished shutting down. */
    public void waitFinished() {
        boolean interrupted = false;
        while (true) {
            try {
                finishedLatch.await();
                break;
            } catch (InterruptedException e) {
                interrupted = true;
            }
        }
        if (interrupted) {
            Thread.currentThread().interrupt();
        }
    }

    /** Blocks until this scheduler finishes shutting down or {@code timeout} elapses. */
    public boolean waitFinished(Duration timeout) {
        try {
            return finishedLatch.await(timeout.toNanos(), TimeUnit.NANOSECONDS);
        } catch (InterruptedException e) {
            Thread.currentThread().interrupt();
            return finished;
        }
    }

    boolean tryAddReactor(Reactor reactor) {
        lock.lock();
        try {
            purgeWeakReactors();
            if (finishing) {
                return false;
            }
            if (reactor.keepAlive()) {
                reactors.add(reactor);
            } else {
                weakReactors.add(new WeakReference<>(reactor, weakReactorQueue));
            }
            return true;
        } finally {
            lock.unlock();
        }
    }

    void removeReactor(Reactor reactor) {
        lock.lock();
        try {
            purgeWeakReactors();
            reactors.remove(reactor);
            if (!reactor.keepAlive()) {
                weakReactors.removeIf(ref -> {
                    Reactor r = ref.get();
                    return r == null || r == reactor;
                });
            }
        } finally {
            lock.unlock();
        }
    }

    private void purgeWeakReactors() {
        WeakReference<?> ref;
        while ((ref = (WeakReference<?>) weakReactorQueue.poll()) != null) {
            weakReactors.remove(ref);
        }
    }

    /** Places {@code action} on this scheduler's queue to run immediately. */
    public void queue(Runnable action) {
        queue(action, 0.0);
    }

    /** Places {@code action} on this scheduler's queue after {@code delayMs} milliseconds. */
    public void queue(Runnable action, double delayMs) {
        if (action == null) {
            return;
        }
        double ms = Timing.normalizeDelay(delayMs);
        lock.lock();
        try {
            if (finishing) {
                return;
            }
            double due = now() + ms;
            long seq = nextSequence++;
            heapPush(new QueuedItem(due, seq, action, null));
            notifyWork();
        } finally {
            lock.unlock();
        }
    }

    /** Places {@code action} on this scheduler's queue after {@code delay}. */
    public void queue(Runnable action, Duration delay) {
        queue(action, Timing.durationToMillis(delay));
    }

    /**
     * Runs {@code action} on this scheduler and returns its result.
     *
     * <ul>
     *   <li>If called on this scheduler's own thread/turn, runs inline.</li>
     *   <li>On a threaded scheduler, blocks the calling thread until {@code action} finishes and
     *       rethrows any exception thrown by {@code action}.</li>
     *   <li>On a {@link FakeClock} scheduler, runs inline when no other scheduler is active, or
     *       throws {@link ReactiveException} if another scheduler is currently active.</li>
     * </ul>
     */
    public <T> T run(Supplier<T> action) {
        if (action == null) {
            return null;
        }
        if (finishing) {
            throw new ReactiveException("Scheduler is shutting down");
        }
        Scheduler current = Ambient.CURRENT_SCHEDULER.get();
        if (current == this) {
            return action.get();
        }

        if (supportsBlockingRun()) {
            return runBlocking(action);
        }

        if (current != null) {
            throw new ReactiveException(
                "Cannot synchronously run on a scheduler while another scheduler is current");
        }
        Ambient.CURRENT_SCHEDULER.set(this);
        try {
            return action.get();
        } finally {
            Ambient.CURRENT_SCHEDULER.set(null);
        }
    }

    /** Runs {@code action} synchronously on this scheduler. */
    public void run(Runnable action) {
        if (action == null) {
            return;
        }
        run(() -> {
            action.run();
            return null;
        });
    }

    protected <T> T runBlocking(Supplier<T> action) {
        CountDownLatch done = new CountDownLatch(1);
        AtomicReference<T> resultRef = new AtomicReference<>();
        AtomicReference<Throwable> errorRef = new AtomicReference<>();
        AtomicReference<Boolean> ran = new AtomicReference<>(Boolean.FALSE);

        Runnable wrapper = () -> {
            try {
                resultRef.set(action.get());
                ran.set(Boolean.TRUE);
            } catch (Throwable t) {
                errorRef.set(t);
            } finally {
                done.countDown();
            }
        };

        lock.lock();
        try {
            if (finishing) {
                throw new ReactiveException("Scheduler is shutting down");
            }
            long seq = nextSequence++;
            heapPush(new QueuedItem(now(), seq, wrapper, done::countDown));
            notifyWork();
        } finally {
            lock.unlock();
        }

        boolean interrupted = false;
        while (true) {
            try {
                done.await();
                break;
            } catch (InterruptedException e) {
                interrupted = true;
            }
        }
        if (interrupted) {
            Thread.currentThread().interrupt();
        }

        Throwable err = errorRef.get();
        if (err != null) {
            sneakyThrow(err);
        }
        if (!Boolean.TRUE.equals(ran.get())) {
            throw new ReactiveException("Scheduler shut down before action ran");
        }
        return resultRef.get();
    }

    @SuppressWarnings("unchecked")
    private static <E extends Throwable> void sneakyThrow(Throwable t) throws E {
        throw (E) t;
    }

    /**
     * Runs {@code reaction} inline on this scheduler.
     *
     * @throws ReactiveException if another scheduler is current or another reaction is recording
     */
    public void execute(Reaction reaction) {
        if (reaction == null || finishing) {
            return;
        }
        if (reaction.scheduler() != this) {
            throw new ReactiveException("execute can only be performed on the reaction's scheduler");
        }
        Scheduler current = Ambient.CURRENT_SCHEDULER.get();
        if (current != null && current != this) {
            throw new ReactiveException("execute can only be performed on the reaction's scheduler");
        }
        if (Ambient.RECORDING_REACTION.get() != null) {
            throw new ReactiveException("Cannot execute a reaction while another one is recording");
        }

        Scheduler prevSched = Ambient.CURRENT_SCHEDULER.get();
        Ambient.CURRENT_SCHEDULER.set(this);
        Reaction beforeReaction = Ambient.CURRENT_REACTION.get();
        boolean addedOuter = false;
        if (beforeReaction != null && !outers.contains(beforeReaction)) {
            outers.add(beforeReaction);
            addedOuter = true;
        }
        try {
            boolean already = outers.contains(reaction);
            if (!already) {
                requeue(reaction, Timing.TimingChange.UNSCHEDULE);
            }
            reaction.nestedRun(already);
        } finally {
            if (addedOuter) {
                outers.remove(beforeReaction);
            }
            Ambient.CURRENT_SCHEDULER.set(prevSched);
        }
    }

    /** Requests shutdown of this scheduler and disposal of all its reactors. */
    public void shutdown() {
        lock.lock();
        try {
            if (finishing) {
                return;
            }
            finishing = true;
            notifyWork();
        } finally {
            lock.unlock();
        }
    }

    void requeue(Reaction reaction, Timing.TimingChange change) {
        lock.lock();
        try {
            if (finishing && change.startAt < Timing.INF) {
                return;
            }
            Timing newTiming = reaction.timing.apply(change);
            reaction.timing = newTiming;
            QueuedItem existing = reaction.heapItem;

            if (!newTiming.isQueued()) {
                if (existing != null) {
                    heapRemove(existing);
                    reaction.heapItem = null;
                }
                return;
            }

            double newDue = newTiming.effectiveStart();
            if (existing != null) {
                if (existing.due == newDue) {
                    return;
                }
                double oldDue = existing.due;
                existing.due = newDue;
                if (newDue < oldDue) {
                    siftUp(existing.heapIndex);
                } else {
                    siftDown(existing.heapIndex);
                }
            } else {
                long seq = nextSequence++;
                QueuedItem item = new QueuedItem(newDue, seq, reaction, reaction.keepAlive);
                reaction.heapItem = item;
                heapPush(item);
            }
            notifyWork();
        } finally {
            lock.unlock();
        }
    }

    void unschedule(Reaction reaction) {
        lock.lock();
        try {
            reaction.timing = Timing.UNSCHEDULED;
            QueuedItem existing = reaction.heapItem;
            if (existing != null) {
                heapRemove(existing);
                reaction.heapItem = null;
            }
        } finally {
            lock.unlock();
        }
    }

    // ---- Indexed min-heap (caller holds lock) ----

    private void heapPush(QueuedItem item) {
        int idx = heap.size();
        item.heapIndex = idx;
        heap.add(item);
        siftUp(idx);
    }

    private QueuedItem heapPop() {
        QueuedItem top = heap.get(0);
        int lastIdx = heap.size() - 1;
        QueuedItem last = heap.remove(lastIdx);
        top.heapIndex = -1;
        if (!heap.isEmpty()) {
            last.heapIndex = 0;
            heap.set(0, last);
            siftDown(0);
        }
        return top;
    }

    private void heapRemove(QueuedItem item) {
        int idx = item.heapIndex;
        if (idx < 0 || idx >= heap.size()) {
            return;
        }
        int lastIdx = heap.size() - 1;
        QueuedItem last = heap.remove(lastIdx);
        item.heapIndex = -1;
        if (idx < heap.size()) {
            last.heapIndex = idx;
            heap.set(idx, last);
            siftUp(idx);
            siftDown(last.heapIndex);
        }
    }

    private void siftUp(int idx) {
        while (idx > 0) {
            int parent = (idx - 1) >>> 1;
            if (less(heap.get(idx), heap.get(parent))) {
                swap(idx, parent);
                idx = parent;
            } else {
                break;
            }
        }
    }

    private void siftDown(int idx) {
        int n = heap.size();
        while (true) {
            int left = (idx << 1) + 1;
            int right = left + 1;
            int smallest = idx;
            if (left < n && less(heap.get(left), heap.get(smallest))) {
                smallest = left;
            }
            if (right < n && less(heap.get(right), heap.get(smallest))) {
                smallest = right;
            }
            if (smallest != idx) {
                swap(idx, smallest);
                idx = smallest;
            } else {
                break;
            }
        }
    }

    private void swap(int i, int j) {
        QueuedItem a = heap.get(i);
        QueuedItem b = heap.get(j);
        heap.set(i, b);
        heap.set(j, a);
        b.heapIndex = i;
        a.heapIndex = j;
    }

    // ---- Dispatch & execution ----

    /** Called under {@link #lock} whenever new work or shutdown arrives. */
    protected void notifyWork() {
        if (usesThread) {
            workAvailable.signal();
        } else {
            scheduleClockTurn(false);
        }
    }

    private void postMicrotask(FakeClock fc) {
        final long gen = microGen;
        fc.queueMicrotask(() -> {
            lock.lock();
            boolean stale = (gen != microGen);
            lock.unlock();
            if (stale) {
                return;
            }
            clockTurn();
        });
    }

    /** Schedules a turn on FakeClock (caller holds lock). */
    protected void scheduleClockTurn(boolean forceTimer) {
        if (!(clock instanceof FakeClock fc)) {
            return;
        }
        if (finished) {
            return;
        }
        if (finishing) {
            if (!"micro".equals(posted)) {
                cancelClockTimer(fc);
                posted = "micro";
                postMicrotask(fc);
            }
            return;
        }
        if (heap.isEmpty()) {
            cancelClockTimer(fc);
            return;
        }

        double nextDue = heap.get(0).due;
        double now = fc.now();
        if (nextDue <= now && !forceTimer) {
            if (!"micro".equals(posted)) {
                cancelClockTimer(fc);
                posted = "micro";
                postMicrotask(fc);
            }
        } else {
            if ("micro".equals(posted)) {
                if (!forceTimer) {
                    return;
                }
                microGen++;
                posted = null;
            }
            double delay = Math.max(0.0, nextDue - now);
            double targetDue = now + delay;
            if ("timer".equals(posted) && timerDue != null && timerDue <= targetDue) {
                return;
            }
            cancelClockTimer(fc);
            posted = "timer";
            timerDue = targetDue;
            timerId = fc.setTimeout(this::clockTurn, delay);
        }
    }

    private void cancelClockTimer(FakeClock fc) {
        if (timerId != null) {
            fc.clearTimeout(timerId);
        }
        timerId = null;
        timerDue = null;
        if ("timer".equals(posted)) {
            posted = null;
        }
    }

    private void clockTurn() {
        lock.lock();
        try {
            posted = null;
            timerId = null;
            timerDue = null;
        } finally {
            lock.unlock();
        }
        runBatch(true);
    }

    /**
     * Drains up to {@code maxBatchItems} / {@code maxBatchMillis} of due work.
     *
     * @return {@code true} if the scheduler finished shutting down
     */
    protected boolean runBatch(boolean yieldWithTimer) {
        Scheduler prevSched = Ambient.CURRENT_SCHEDULER.get();
        Ambient.CURRENT_SCHEDULER.set(this);
        double startTime = now();
        int count = 0;
        boolean yielded = false;
        try {
            while (true) {
                QueuedItem item;
                Reaction reaction;
                lock.lock();
                try {
                    if (finishing) {
                        break;
                    }
                    if (heap.isEmpty()) {
                        break;
                    }
                    double now = now();
                    if (heap.get(0).due > now) {
                        break;
                    }
                    if (count >= maxBatchItems || (count > 0 && (now - startTime) >= maxBatchMillis)) {
                        yielded = true;
                        break;
                    }
                    item = heapPop();
                    reaction = item.getReaction();
                    if (reaction != null) {
                        reaction.heapItem = null;
                        reaction.timing = Timing.UNSCHEDULED;
                    }
                } finally {
                    lock.unlock();
                }

                count++;
                if (item.action != null) {
                    Reactive.safeInvoke(item.action);
                } else if (reaction != null) {
                    reaction.run();
                }
            }
        } finally {
            Ambient.CURRENT_SCHEDULER.set(prevSched);
        }

        if (finishing) {
            finishShutdown();
            return true;
        }

        if (yieldWithTimer) {
            lock.lock();
            try {
                scheduleClockTurn(yielded);
            } finally {
                lock.unlock();
            }
        }
        return false;
    }

    protected boolean hasPendingWork() {
        return !heap.isEmpty();
    }

    protected double nextDueTime() {
        return heap.isEmpty() ? Timing.INF : heap.get(0).due;
    }

    private void threadLoop() {
        try {
            while (true) {
                lock.lock();
                try {
                    while (!finishing) {
                        if (heap.isEmpty()) {
                            workAvailable.awaitUninterruptibly();
                        } else {
                            double waitMs = heap.get(0).due - now();
                            if (waitMs <= 0.0) {
                                break;
                            }
                            long waitNanos = (long) Math.ceil(waitMs * 1_000_000.0);
                            if (waitNanos > 0) {
                                try {
                                    workAvailable.awaitNanos(waitNanos);
                                } catch (InterruptedException ignored) {
                                    // Re-check condition
                                }
                            }
                        }
                    }
                    if (finishing) {
                        break;
                    }
                } finally {
                    lock.unlock();
                }

                if (runBatch(false)) {
                    return;
                }
                Thread.yield();
            }
        } finally {
            finishShutdown();
        }
    }

    protected void finishShutdown() {
        List<Reactor> toDispose;
        List<QueuedItem> dropped;
        lock.lock();
        try {
            if (finished) {
                return;
            }
            finished = true;
            if (clock instanceof FakeClock fc) {
                cancelClockTimer(fc);
            }
            posted = null;
            toDispose = new ArrayList<>(reactors);
            reactors.clear();
            purgeWeakReactors();
            for (WeakReference<Reactor> ref : weakReactors) {
                Reactor r = ref.get();
                if (r != null) {
                    toDispose.add(r);
                }
            }
            weakReactors.clear();
            dropped = new ArrayList<>(heap);
            heap.clear();
            for (QueuedItem item : dropped) {
                item.heapIndex = -1;
                Reaction rx = item.getReaction();
                if (rx != null) {
                    rx.heapItem = null;
                    rx.timing = Timing.UNSCHEDULED;
                }
            }
        } finally {
            lock.unlock();
        }

        for (Reactor r : toDispose) {
            r.disposeFromShutdown();
        }
        // Unblock any pending runBlocking callers whose wrapper was dropped before running
        for (QueuedItem item : dropped) {
            if (item.onDrop != null) {
                item.onDrop.run();
            }
        }
        Registry.unregister(this);
        finishedLatch.countDown();
    }

    @Override
    public String toString() {
        return name != null ? "Scheduler(" + name + ")" : "Scheduler";
    }
}
