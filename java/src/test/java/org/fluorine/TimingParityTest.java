package org.fluorine;

import static org.junit.jupiter.api.Assertions.*;

import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.atomic.AtomicInteger;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;

/** Case-by-case port of {@code js/test/timing.test.js}. */
class TimingParityTest {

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
    void runsADelayedTriggerAtTheEarliestRequestedTime() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        AtomicInteger runs = new AtomicInteger();
        Reaction reaction = reactor.add(runs::incrementAndGet);
        clock.drain();
        reaction.trigger(5000);
        reaction.trigger(800);
        reaction.trigger(8000);
        clock.advance(799);
        assertEquals(1, runs.get());
        clock.advance(1);
        assertEquals(2, runs.get());
        clock.advance(10000);
        assertEquals(2, runs.get());
    }

    @Test
    void movesAFutureStartToNowWhenAnOrdinaryTriggerOrAWriteArrives() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> reg = new Register<>(0);
        AtomicInteger runs = new AtomicInteger();
        Reaction reaction = reactor.add(() -> {
            runs.incrementAndGet();
            reg.value();
        });
        clock.drain();
        reaction.trigger(5000);
        reaction.trigger();
        clock.drain();
        assertEquals(2, runs.get());

        reaction.trigger(5000);
        reg.setValue(1);
        clock.drain();
        assertEquals(3, runs.get());
        clock.advance(5000);
        assertEquals(3, runs.get());
    }

    @Test
    void holdsAQueuedReactionUntilTheLaterSuspension() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        AtomicInteger runs = new AtomicInteger();
        Reaction reaction = reactor.add(runs::incrementAndGet);
        clock.drain();
        reaction.suspend(800);
        reaction.suspend(100);
        reaction.trigger();
        clock.advance(799);
        assertEquals(1, runs.get());
        clock.advance(1);
        assertEquals(2, runs.get());
        clock.advance(1000);
        assertEquals(2, runs.get());
    }

    @Test
    void doesNotRunAReactionThatIsOnlySuspended() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        AtomicInteger runs = new AtomicInteger();
        Reaction reaction = reactor.add(runs::incrementAndGet);
        clock.drain();
        reaction.suspend(200);
        clock.advance(500);
        assertEquals(1, runs.get());
        reaction.trigger();
        clock.drain();
        assertEquals(2, runs.get());
    }

    @Test
    void letsARunScheduleItsOwnNextTimeAndAHoldRemembersATrigger() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> reg = new Register<>(0);
        AtomicInteger after = new AtomicInteger();
        AtomicInteger held = new AtomicInteger();
        reactor.add(() -> {
            if (after.incrementAndGet() == 1) Reaction.runAfter(300);
        });
        reactor.add(() -> {
            held.incrementAndGet();
            reg.value();
            Reaction.runNotBefore(500);
        });
        clock.drain();
        assertEquals(1, after.get());
        assertEquals(1, held.get());
        clock.advance(299);
        assertEquals(1, after.get());
        clock.advance(1);
        assertEquals(2, after.get());
        reg.setValue(1);
        clock.advance(199);
        assertEquals(1, held.get());
        clock.advance(1);
        assertEquals(2, held.get());
    }

    @Test
    void runsAtTheLaterOfAFutureStartAndASuspension() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            if (runs.incrementAndGet() == 1) {
                Reaction.runAfter(1000);
                Reaction.runNotBefore(500);
            }
        });
        clock.drain();
        clock.advance(499);
        assertEquals(1, runs.get());
        clock.advance(1);
        assertEquals(1, runs.get());
        clock.advance(500);
        assertEquals(2, runs.get());
    }

    @Test
    void clearsASuspensionWhenTheReactionIsDisposed() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> reg = new Register<>(0);
        AtomicInteger runs = new AtomicInteger();
        Reaction reaction = reactor.add(() -> {
            runs.incrementAndGet();
            reg.value();
        });
        clock.drain();
        reaction.suspend(10000);
        reaction.dispose();
        clock.drain();
        reg.setValue(1);
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void waitsToRunADelayedActionAndDropsItWhenShutdownBegins() {
        Scheduler scheduler = new Scheduler("s", clock);
        Reactor reactor = new Reactor(new Scheduler("r", clock));
        AtomicInteger a = new AtomicInteger();
        AtomicInteger b = new AtomicInteger();
        AtomicInteger dropped = new AtomicInteger();
        scheduler.queue(() -> a.set(1), 800);
        reactor.queue(() -> b.set(1), 800);
        clock.advance(799);
        assertEquals(0, a.get());
        assertEquals(0, b.get());
        clock.advance(1);
        assertEquals(1, a.get());
        assertEquals(1, b.get());

        scheduler.queue(dropped::incrementAndGet, 5000);
        scheduler.shutdown();
        clock.advance(10000);
        assertEquals(0, dropped.get());
        assertTrue(scheduler.isFinished());
    }

    @Test
    void rejectsANegativeDelay() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Reaction reaction = reactor.add(() -> {});
        clock.drain();
        assertThrows(ReactiveException.class, () -> reaction.trigger(-1));
        assertThrows(ReactiveException.class, () -> reactor.queue(() -> {}, Double.NaN));
    }
}
