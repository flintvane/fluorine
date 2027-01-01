package org.fluorine;

import static org.junit.jupiter.api.Assertions.*;

import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.concurrent.atomic.AtomicReference;
import java.util.logging.Handler;
import java.util.logging.LogRecord;
import java.util.logging.Logger;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;

/** Case-by-case port of {@code js/test/scheduler.test.js}. */
class SchedulerParityTest {

    private final List<Throwable> errors = new ArrayList<>();
    private FakeClock clock;

    @BeforeEach
    void setUp() {
        clock = new FakeClock();
        Reactive.setUnhandledException(errors::add);
    }

    @AfterEach
    void cleanup() {
        Scheduler.setDefault(null);
        Scheduler.setClock(null);
        Reactive.setUnhandledException(null);
    }

    @Test
    void usesTheCurrentSchedulerThenTheDefaultAndThrowsWhenBothAreMissing() {
        Scheduler.setDefault(null);
        assertNull(Scheduler.current());
        assertThrows(ReactiveException.class, Reactor::new);
        assertThrows(ReactiveException.class, () -> new Reactor((Scheduler) null));
        assertEquals(0, errors.size());

        Scheduler fallback = new Scheduler("fallback", clock);
        Scheduler.setDefault(fallback);
        assertSame(fallback, Scheduler.getDefault());
        assertSame(fallback, new Reactor().scheduler());

        Scheduler explicit = new Scheduler("explicit", clock);
        assertSame(explicit, new Reactor(explicit).scheduler());

        AtomicReference<Scheduler> seenFromTurn = new AtomicReference<>();
        AtomicReference<Scheduler> seenNullArgument = new AtomicReference<>();
        Scheduler other = new Scheduler("other", clock);
        new Reactor(other).add(() -> {
            seenFromTurn.set(new Reactor().scheduler());
            seenNullArgument.set(new Reactor((Scheduler) null).scheduler());
        });
        clock.drain();
        assertSame(other, seenFromTurn.get());
        assertSame(fallback, seenNullArgument.get());
        assertNull(Scheduler.current());
    }

    @Test
    void rejectsAnEmptyNameAndRunsWorkPassedToRun() {
        assertThrows(ReactiveException.class, () -> new Scheduler("   ", clock));
        Scheduler scheduler = new Scheduler("s", clock);
        assertEquals(4, scheduler.run(() -> 4));
        scheduler.run((Runnable) null);
        AtomicBoolean seen = new AtomicBoolean();
        scheduler.queue(() -> {
            seen.set(Scheduler.current() == scheduler);
            assertSame(scheduler, scheduler.run(Scheduler::current));
        });
        clock.drain();
        assertTrue(seen.get());
        assertNull(Scheduler.current());
    }

    @Test
    void refusesRunWhileAnotherSchedulerIsCurrent() {
        Scheduler first = new Scheduler("first", clock);
        Scheduler second = new Scheduler("second", clock);
        AtomicReference<Throwable> caught = new AtomicReference<>();
        new Reactor(first).add(() -> {
            try {
                second.run(() -> {});
            } catch (Throwable error) {
                caught.set(error);
            }
        });
        clock.drain();
        assertInstanceOf(ReactiveException.class, caught.get());
    }

    @Test
    void runsDueReactionsQueuedBeforeTheTurnTogetherOnTheFirstMicrotask() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        List<String> order = new ArrayList<>();
        reactor.add(() -> order.add("a"));
        reactor.add(() -> order.add("b"));
        assertEquals(List.of(), order);
        clock.flush();
        assertEquals(List.of("a", "b"), order);
    }

    @Test
    void doesNotRunQueuedWorkAfterShutdownAndASecondShutdownDoesNothing() {
        Scheduler scheduler = new Scheduler("s", clock);
        Reactor reactor = new Reactor(scheduler);
        Register<Integer> reg = new Register<>(0);
        AtomicInteger runs = new AtomicInteger();
        AtomicInteger action = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            reg.value();
        });
        clock.drain();
        scheduler.queue(action::incrementAndGet);
        reg.setValue(1);
        scheduler.shutdown();
        scheduler.shutdown();
        clock.drain();
        assertEquals(1, runs.get());
        assertEquals(0, action.get());
        assertNull(reactor.add(() -> {}));
        reg.setValue(2);
        clock.drain();
        assertEquals(1, runs.get());
        assertTrue(scheduler.isFinished());
    }

    @Test
    void letsTheRunningReactionFinishAndBeTheLastWork() {
        Scheduler scheduler = new Scheduler("s", clock);
        Reactor reactor = new Reactor(scheduler);
        Register<Integer> reg = new Register<>(0);
        AtomicInteger runs = new AtomicInteger();
        AtomicBoolean finishing = new AtomicBoolean();
        reactor.add(() -> {
            int n = runs.incrementAndGet();
            reg.value();
            if (n == 1) {
                reg.setValue(1);
                scheduler.shutdown();
                finishing.set(scheduler.isFinishing());
                scheduler.queue(() -> runs.addAndGet(10));
            }
        });
        clock.drain();
        assertTrue(finishing.get());
        assertEquals(1, runs.get());
        assertTrue(scheduler.isFinished());
        assertNull(Reaction.current());
    }

    @Test
    void shutsEverySchedulerDownAndDoesNotWaitForTheCurrentOne() {
        Scheduler first = new Scheduler("first", clock);
        Scheduler second = new Scheduler("second", clock);
        new Reactor(first).add(Reactive::shutdown);
        clock.drain();
        assertTrue(first.isFinished());
        assertTrue(second.isFinished());
    }

    @Test
    void warnsWhenNoHandlerIsAttachedAndWhenAHandlerThrows() {
        List<String> warnings = new ArrayList<>();
        Logger logger = Logger.getLogger("org.fluorine");
        Handler handler = new Handler() {
            @Override public void publish(LogRecord record) { warnings.add(record.getMessage()); }
            @Override public void flush() {}
            @Override public void close() {}
        };
        logger.addHandler(handler);
        try {
            Reactive.setUnhandledException(null);
            Reactor reactor = new Reactor(new Scheduler("s", clock));
            reactor.add(() -> { throw new RuntimeException("bare"); });
            clock.drain();
            assertEquals(1, warnings.size());
            assertTrue(warnings.get(0).contains("Fluorine warning"));

            warnings.clear();
            Reactive.setUnhandledException(error -> { throw new RuntimeException("handler"); });
            reactor.add(() -> { throw new RuntimeException("again"); });
            clock.drain();
            assertEquals(2, warnings.size());
        } finally {
            logger.removeHandler(handler);
        }
    }

    @Test
    void runsAReactionOnTheSchedulerThreadAndADelayOnATimer() throws Exception {
        Scheduler scheduler = new Scheduler("real");
        Reactor reactor = new Reactor(scheduler);
        Register<Integer> reg = new Register<>(1);
        List<Integer> seen = java.util.Collections.synchronizedList(new ArrayList<>());
        Reaction reaction = reactor.add(() -> seen.add(reg.value()));
        try {
            assertEquals(List.of(), seen);
            until(() -> seen.size() == 1);
            assertEquals(List.of(1), seen);
            reg.setValue(2);
            until(() -> seen.size() == 2);
            assertEquals(List.of(1, 2), seen);

            reaction.trigger(40);
            Thread.sleep(15);
            assertEquals(List.of(1, 2), seen);
            Thread.sleep(120);
            assertEquals(List.of(1, 2, 2), seen);
        } finally {
            scheduler.shutdown();
            until(scheduler::isFinished);
        }
    }

    private static void until(java.util.function.BooleanSupplier predicate) throws InterruptedException {
        for (int i = 0; i < 200; i++) {
            if (predicate.getAsBoolean()) return;
            Thread.sleep(10);
        }
        fail("condition was not met");
    }

    @Test
    void doesNotMoveTimeUntilAdvanceIsCalled() {
        FakeClock c = new FakeClock(10);
        AtomicInteger fired = new AtomicInteger();
        c.setTimeout(fired::incrementAndGet, 5);
        c.flush();
        assertEquals(0, fired.get());
        c.advance(4);
        assertEquals(0, fired.get());
        c.advance(1);
        assertEquals(1, fired.get());
        assertEquals(15, c.time());
        assertThrows(IllegalArgumentException.class, () -> c.advance(-1));
    }

    static class CountingClock extends FakeClock {
        int timers;
        int zero;

        @Override
        public synchronized long setTimeout(Runnable fn, double delayMs) {
            timers++;
            if (delayMs == 0) zero++;
            return super.setTimeout(fn, delayMs);
        }
    }

    @Test
    void drainsTwentyDueActionsInOneScheduledTurn() {
        CountingClock c = new CountingClock();
        Scheduler scheduler = new Scheduler("s", c);
        AtomicInteger ran = new AtomicInteger();
        for (int i = 0; i < 20; i++) scheduler.queue(ran::incrementAndGet);
        c.flush();
        assertEquals(20, ran.get());
        assertEquals(0, c.zero);
        assertEquals(0, c.timers);
        scheduler.shutdown();
    }

    @Test
    void yieldsWithAZeroDelayTimerWhenTheItemBudgetIsUsedUpThenResumes() {
        CountingClock c = new CountingClock();
        Scheduler scheduler = new Scheduler("items", c, 8.0, 8);
        AtomicInteger ran = new AtomicInteger();
        for (int i = 0; i < 20; i++) scheduler.queue(ran::incrementAndGet);
        c.flush();
        assertEquals(8, ran.get());
        assertEquals(1, c.zero);
        c.drain();
        assertEquals(20, ran.get());
        assertEquals(2, c.zero);
        scheduler.shutdown();
    }

    static final class SteppingClock extends CountingClock {
        void bump(double ms) {
            try {
                var field = FakeClock.class.getDeclaredField("time");
                field.setAccessible(true);
                synchronized (this) {
                    field.setDouble(this, field.getDouble(this) + ms);
                }
            } catch (ReflectiveOperationException e) {
                throw new RuntimeException(e);
            }
        }
    }

    @Test
    void yieldsWhenTheTimeBudgetIsUsedUpThenResumes() throws Exception {
        SteppingClock c = new SteppingClock();
        Scheduler scheduler = new Scheduler("time", c, 8.0, 1000);
        AtomicInteger ran = new AtomicInteger();
        for (int i = 0; i < 5; i++) {
            scheduler.queue(() -> {
                ran.incrementAndGet();
                c.bump(5);
            });
        }
        c.flush();
        assertEquals(2, ran.get());
        assertEquals(1, c.zero);
        c.drain();
        assertEquals(4, ran.get());
        assertEquals(2, c.zero);
        c.drain();
        assertEquals(5, ran.get());
        scheduler.shutdown();
    }

    @Test
    void stopsTheBatchWhenShutdownIsCalledInsideAnItem() {
        Scheduler scheduler = new Scheduler("s", clock);
        List<Integer> ran = new ArrayList<>();
        scheduler.queue(() -> {
            ran.add(1);
            scheduler.shutdown();
        });
        scheduler.queue(() -> ran.add(2));
        scheduler.queue(() -> ran.add(3));
        clock.drain();
        assertEquals(List.of(1), ran);
        assertTrue(scheduler.isFinished());
    }

    @Test
    void letsAReactionThatRetriggersItselfYieldSoShutdownCanFinish() {
        Scheduler scheduler = new Scheduler("loop", clock, 8.0, 16);
        Reactor reactor = new Reactor(scheduler);
        Register<Integer> reg = new Register<>(0);
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            int value = reg.value();
            reg.setValue(value + 1);
        });
        clock.flush();
        assertEquals(16, runs.get());
        scheduler.shutdown();
        clock.drain();
        assertEquals(16, runs.get());
        assertTrue(scheduler.isFinished());
    }

    @Test
    void rejectsANegativeBatchBudget() {
        assertThrows(ReactiveException.class, () -> new Scheduler("bad", clock, -1, 64));
        assertThrows(ReactiveException.class, () -> new Scheduler("bad", clock, 8, 0));
    }
}
