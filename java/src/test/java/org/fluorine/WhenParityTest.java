package org.fluorine;

import static org.junit.jupiter.api.Assertions.*;

import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.concurrent.atomic.AtomicReference;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;

/** Case-by-case port of {@code js/test/when.test.js}. */
class WhenParityTest {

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
    void runsTheActionOnceWhenThePredicateIsAlreadyTrueButNotInline() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Boolean> ready = new Register<>(true);
        AtomicInteger checks = new AtomicInteger();
        AtomicInteger fired = new AtomicInteger();
        reactor.when(() -> {
            checks.incrementAndGet();
            return ready.value();
        }, fired::incrementAndGet);
        assertEquals(0, checks.get());
        assertEquals(0, fired.get());
        clock.drain();
        assertEquals(1, checks.get());
        assertEquals(1, fired.get());

        ready.setValue(false);
        ready.setValue(true);
        clock.drain();
        assertEquals(1, checks.get());
        assertEquals(1, fired.get());
    }

    @Test
    void waitsUntilALaterWriteMakesThePredicateTrue() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> count = new Register<>(0);
        AtomicInteger fired = new AtomicInteger();
        reactor.when(() -> count.value() >= 3, fired::incrementAndGet);
        clock.drain();
        assertEquals(0, fired.get());
        count.setValue(1);
        clock.drain();
        assertEquals(0, fired.get());
        count.setValue(2);
        clock.drain();
        assertEquals(0, fired.get());
        count.setValue(3);
        clock.drain();
        assertEquals(1, fired.get());
    }

    @Test
    void checksAPredicateOverSeveralRegistersAndIgnoresChangesThatLeaveItFalse() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> x = new Register<>(0);
        Register<Integer> y = new Register<>(0);
        Register<Boolean> enabled = new Register<>(false);
        AtomicInteger checks = new AtomicInteger();
        AtomicInteger fired = new AtomicInteger();
        reactor.when(() -> {
            checks.incrementAndGet();
            int sum = x.value() + y.value();
            boolean on = enabled.value();
            return on && sum > 10;
        }, fired::incrementAndGet);
        clock.drain();
        assertEquals(1, checks.get());
        x.setValue(6);
        clock.drain();
        y.setValue(6);
        clock.drain();
        assertEquals(0, fired.get());
        assertEquals(3, checks.get());
        enabled.setValue(true);
        clock.drain();
        assertEquals(1, fired.get());
        assertEquals(4, checks.get());
    }

    @Test
    void doesNotSubscribeToARegisterThePredicateStoppedReading() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Boolean> useA = new Register<>(true);
        Register<Integer> a = new Register<>(0);
        Register<Integer> b = new Register<>(0);
        AtomicInteger checks = new AtomicInteger();
        AtomicInteger fired = new AtomicInteger();
        reactor.when(() -> {
            checks.incrementAndGet();
            return useA.value() ? a.value() > 5 : b.value() > 5;
        }, fired::incrementAndGet);
        clock.drain();
        useA.setValue(false);
        clock.drain();
        assertEquals(2, checks.get());
        a.setValue(9);
        clock.drain();
        assertEquals(2, checks.get());
        assertEquals(0, fired.get());
        b.setValue(9);
        clock.drain();
        assertEquals(1, fired.get());
    }

    @Test
    void firesOnlyOnceAndDropsItsReactionSoLaterWritesDoNotCheckAgain() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> count = new Register<>(0);
        AtomicInteger checks = new AtomicInteger();
        AtomicInteger fired = new AtomicInteger();
        reactor.when(() -> {
            checks.incrementAndGet();
            return count.value() > 0;
        }, fired::incrementAndGet);
        clock.drain();
        count.setValue(1);
        clock.drain();
        assertEquals(1, fired.get());
        assertEquals(2, checks.get());
        for (int v : new int[] {2, 0, 3, 0, 4}) {
            count.setValue(v);
            clock.drain();
        }
        assertEquals(1, fired.get());
        assertEquals(2, checks.get());
    }

    @Test
    void doesNotRunAgainWhenTheActionWritesARegisterThePredicateRead() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> count = new Register<>(0);
        AtomicInteger fired = new AtomicInteger();
        reactor.when(() -> count.value() >= 1, () -> {
            fired.incrementAndGet();
            count.setValue(count.value() + 1);
        });
        clock.drain();
        count.setValue(1);
        clock.drain();
        clock.drain();
        assertEquals(1, fired.get());
        assertEquals(2, count.value());
    }

    @Test
    void runsTheActionPausedSoRegistersItReadsDoNotBecomeDependencies() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Boolean> ready = new Register<>(true);
        Register<Integer> other = new Register<>(0);
        AtomicReference<Boolean> recordingDuringAction = new AtomicReference<>();
        reactor.when(ready::value, () -> {
            recordingDuringAction.set(Reaction.isRecording());
            other.value();
        });
        clock.drain();
        assertEquals(Boolean.FALSE, recordingDuringAction.get());
        assertFalse(Reaction.isRecording());
    }

    @Test
    void acceptsANullActionAndStillDiscardsTheWaitingReaction() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Boolean> ready = new Register<>(false);
        AtomicInteger checks = new AtomicInteger();
        reactor.when(() -> {
            checks.incrementAndGet();
            return ready.value();
        }, null);
        clock.drain();
        ready.setValue(true);
        clock.drain();
        assertEquals(2, checks.get());
        assertEquals(0, errors.size());
        ready.setValue(false);
        clock.drain();
        assertEquals(2, checks.get());
    }

    @Test
    void isCancelledByDisposingTheReactorBeforeTheConditionHolds() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Boolean> ready = new Register<>(false);
        AtomicInteger fired = new AtomicInteger();
        reactor.when(ready::value, fired::incrementAndGet);
        clock.drain();
        reactor.dispose();
        ready.setValue(true);
        clock.drain();
        assertEquals(0, fired.get());
    }

    @Test
    void isCancelledByClearingTheReactorAndByDisposalBeforeTheFirstCheck() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Boolean> ready = new Register<>(false);
        AtomicInteger fired = new AtomicInteger();
        reactor.when(ready::value, fired::incrementAndGet);
        clock.drain();
        reactor.clear();
        ready.setValue(true);
        clock.drain();
        assertEquals(0, fired.get());

        Reactor early = new Reactor(new Scheduler("e", clock));
        Register<Boolean> soon = new Register<>(true);
        early.when(soon::value, fired::incrementAndGet);
        early.dispose();
        clock.drain();
        assertEquals(0, fired.get());
    }

    @Test
    void createsNothingOnADisposedReactor() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        reactor.dispose();
        AtomicInteger checks = new AtomicInteger();
        reactor.when(() -> {
            checks.incrementAndGet();
            return true;
        }, () -> {});
        clock.drain();
        assertEquals(0, checks.get());
    }

    @Test
    void reportsAnExceptionFromThePredicateAndKeepsWaiting() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> count = new Register<>(0);
        AtomicInteger fired = new AtomicInteger();
        reactor.when(() -> {
            int v = count.value();
            if (v == 1) throw new RuntimeException("predicate failed");
            return v >= 2;
        }, fired::incrementAndGet);
        clock.drain();
        count.setValue(1);
        clock.drain();
        assertEquals(1, errors.size());
        assertEquals("predicate failed", errors.get(0).getMessage());
        assertEquals(0, fired.get());
        count.setValue(2);
        clock.drain();
        assertEquals(1, fired.get());
        count.setValue(3);
        clock.drain();
        assertEquals(1, fired.get());
    }

    @Test
    void reportsAnExceptionFromTheActionWhichHasAlreadyBeenDiscarded() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Boolean> ready = new Register<>(false);
        AtomicInteger calls = new AtomicInteger();
        reactor.when(ready::value, () -> {
            calls.incrementAndGet();
            throw new RuntimeException("action failed");
        });
        clock.drain();
        ready.setValue(true);
        clock.drain();
        assertEquals(1, calls.get());
        assertEquals(1, errors.size());
        assertEquals("action failed", errors.get(0).getMessage());
        ready.setValue(false);
        ready.setValue(true);
        clock.drain();
        assertEquals(1, calls.get());
    }

    @Test
    void runsOnTheReactorsExplicitSchedulerNotOnAnotherOne() {
        Scheduler worker = new Scheduler("worker", clock);
        Scheduler other = new Scheduler("other", clock);
        Scheduler.setDefault(other);
        Reactor reactor = new Reactor(worker);
        assertSame(worker, reactor.scheduler());
        Register<Boolean> ready = new Register<>(false);
        List<Scheduler> ranOn = new ArrayList<>();
        reactor.when(ready::value, () -> ranOn.add(Scheduler.current()));
        clock.drain();
        ready.setValue(true);
        clock.drain();
        assertEquals(List.of(worker), ranOn);
    }

    @Test
    void usesTheDefaultSchedulerWhenTheReactorIsCreatedWithoutOne() {
        Scheduler fallback = new Scheduler("fallback", clock);
        Scheduler.setDefault(fallback);
        Reactor reactor = new Reactor();
        assertSame(fallback, reactor.scheduler());
        Register<Boolean> ready = new Register<>(true);
        AtomicInteger fired = new AtomicInteger();
        AtomicReference<Scheduler> ranOn = new AtomicReference<>();
        reactor.when(ready::value, () -> {
            fired.incrementAndGet();
            ranOn.set(Scheduler.current());
        });
        assertEquals(0, fired.get());
        clock.drain();
        assertEquals(1, fired.get());
        assertSame(fallback, ranOn.get());
    }

    @Test
    void usesTheAmbientSchedulerWhenTheReactorIsCreatedDuringItsTurn() {
        Scheduler fallback = new Scheduler("fallback", clock);
        Scheduler ambient = new Scheduler("ambient", clock);
        Scheduler.setDefault(fallback);
        Register<Boolean> ready = new Register<>(false);
        AtomicInteger fired = new AtomicInteger();
        AtomicReference<Scheduler> ranOn = new AtomicReference<>();
        AtomicReference<Reactor> reactor = new AtomicReference<>();
        ambient.queue(() -> {
            Reactor created = new Reactor();
            reactor.set(created);
            created.when(ready::value, () -> {
                fired.incrementAndGet();
                ranOn.set(Scheduler.current());
            });
        });
        clock.drain();
        assertSame(ambient, reactor.get().scheduler());
        ready.setValue(true);
        clock.drain();
        assertEquals(1, fired.get());
        assertSame(ambient, ranOn.get());
    }
}
