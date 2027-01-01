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

/** Case-by-case port of {@code js/test/reaction.test.js}. */
class ReactionParityTest {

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
    void followsTheFullNameExampleIncludingABranchThatDropsADependency() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<String> first = new Register<>("Ada");
        Register<String> last = new Register<>("Lovelace");
        List<String> shown = new ArrayList<>();
        reactor.add(() -> shown.add(first.value().isEmpty() ? "Must have a first name" : first.value() + " " + last.value()));
        assertEquals(List.of(), shown);
        clock.drain();
        assertEquals(List.of("Ada Lovelace"), shown);

        last.setValue("Byron");
        first.setValue("Augusta");
        clock.drain();
        assertEquals(List.of("Ada Lovelace", "Augusta Byron"), shown);

        first.setValue("Augusta");
        clock.drain();
        assertEquals(List.of("Ada Lovelace", "Augusta Byron"), shown);

        first.setValue("");
        clock.drain();
        assertEquals(List.of("Ada Lovelace", "Augusta Byron", "Must have a first name"), shown);

        last.setValue("King");
        clock.drain();
        assertEquals(List.of("Ada Lovelace", "Augusta Byron", "Must have a first name"), shown);

        first.setValue("Ada");
        clock.drain();
        assertEquals(List.of("Ada Lovelace", "Augusta Byron", "Must have a first name", "Ada King"), shown);
    }

    @Test
    void keepsASubscriptionWhenTheRegisterIsReadBothNormallyAndPaused() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> reg = new Register<>(0);
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            reg.value();
            Reaction.pause(reg::value);
        });
        clock.drain();
        reg.setValue(1);
        clock.drain();
        assertEquals(2, runs.get());
    }

    @Test
    void dropsARegisterThatIsReadOnlyInsidePause() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> kept = new Register<>(0);
        Register<Integer> dropped = new Register<>(0);
        AtomicInteger runs = new AtomicInteger();
        AtomicReference<String> phase = new AtomicReference<>("both");
        reactor.add(() -> {
            runs.incrementAndGet();
            if (phase.get().equals("both")) {
                kept.value();
                dropped.value();
            } else {
                kept.value();
                Reaction.pause(dropped::value);
            }
        });
        clock.drain();
        phase.set("pause");
        kept.setValue(1);
        clock.drain();
        assertEquals(2, runs.get());
        dropped.setValue(1);
        clock.drain();
        assertEquals(2, runs.get());
        kept.setValue(2);
        clock.drain();
        assertEquals(3, runs.get());
    }

    @Test
    void seesItsOwnWriteAtOnceAndQueuesOneLaterRun() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> reg = new Register<>(0);
        List<Integer> seen = new ArrayList<>();
        reactor.add(() -> {
            if (reg.value() == 0) reg.setValue(4);
            seen.add(reg.value());
        });
        clock.drain();
        assertEquals(List.of(4, 4), seen);
    }

    @Test
    void coalescesTriggersThatArriveBeforeTheRunAndKeepsTheFirstQueuePosition() {
        Scheduler scheduler = new Scheduler("s", clock);
        Reactor reactor = new Reactor(scheduler);
        List<String> order = new ArrayList<>();
        AtomicBoolean record = new AtomicBoolean();
        Reaction first = reactor.add(() -> {
            if (record.get()) order.add("r1");
        });
        Reaction second = reactor.add(() -> {
            if (record.get()) order.add("r2");
        });
        clock.drain();
        record.set(true);
        scheduler.queue(() -> order.add("a1"));
        first.trigger();
        reactor.queue(() -> order.add("a2"));
        second.trigger();
        scheduler.queue(() -> order.add("a3"));
        first.trigger();
        clock.drain();
        assertEquals(List.of("a1", "r1", "a2", "r2", "a3"), order);
    }

    @Test
    void sendsASelfTriggerToTheEndOfTheQueue() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> reg = new Register<>(0);
        List<String> order = new ArrayList<>();
        AtomicBoolean go = new AtomicBoolean();
        Reaction second = reactor.add(() -> {
            if (go.get()) order.add("r2");
        });
        Reaction third = reactor.add(() -> {
            if (go.get()) order.add("r3");
        });
        Reaction first = reactor.add(() -> {
            int value = reg.value();
            if (!go.get()) return;
            order.add("r1");
            if (value == 0) {
                second.trigger();
                third.trigger();
            }
            if (value < 3) reg.setValue(value + 1);
        });
        clock.drain();
        go.set(true);
        first.trigger();
        clock.drain();
        assertEquals(List.of("r1", "r2", "r3", "r1", "r1", "r1"), order);
    }

    @Test
    void seesSeveralWritesFromOneReactionTogether() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> a = new Register<>(0);
        Register<Integer> b = new Register<>(0);
        List<List<Integer>> seen = new ArrayList<>();
        AtomicBoolean write = new AtomicBoolean();
        Reaction writer = reactor.add(() -> {
            if (!write.get()) return;
            a.setValue(1);
            b.setValue(2);
        });
        reactor.add(() -> seen.add(List.of(a.value(), b.value())));
        clock.drain();
        seen.clear();
        write.set(true);
        writer.trigger();
        clock.drain();
        assertEquals(List.of(List.of(1, 2)), seen);
    }

    @Test
    void reportsCurrentAndRecordingAroundAPause() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        AtomicReference<Reaction> seen = new AtomicReference<>();
        AtomicBoolean before = new AtomicBoolean();
        AtomicBoolean paused = new AtomicBoolean(true);
        AtomicBoolean after = new AtomicBoolean();
        Reaction created = reactor.add(() -> {
            before.set(Reaction.isRecording());
            seen.set(Reaction.pause(() -> {
                paused.set(Reaction.isRecording());
                return Reaction.current();
            }));
            after.set(Reaction.isRecording());
        });
        clock.drain();
        assertSame(created, seen.get());
        assertTrue(before.get());
        assertFalse(paused.get());
        assertTrue(after.get());
        assertNull(Reaction.current());
        assertFalse(Reaction.isRecording());
    }

    @Test
    void resumesAfterAScopeIsDisposedAndIgnoresASecondDispose() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> reg = new Register<>(0);
        AtomicInteger runs = new AtomicInteger();
        AtomicBoolean recordingAfter = new AtomicBoolean();
        AtomicBoolean stayedPaused = new AtomicBoolean();
        reactor.add(() -> {
            runs.incrementAndGet();
            PauseScope scope = Reaction.pause();
            reg.value();
            scope.close();
            scope.close();
            recordingAfter.set(Reaction.isRecording());
            PauseScope inner = Reaction.pause();
            scope.close();
            stayedPaused.set(!Reaction.isRecording());
            inner.close();
        });
        clock.drain();
        assertTrue(recordingAfter.get());
        assertTrue(stayedPaused.get());
        reg.setValue(1);
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void returnsAPausedReadAndRestoresRecordingWhenTheFunctionThrows() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> tracked = new Register<>(0);
        Register<Integer> hidden = new Register<>(1);
        AtomicInteger runs = new AtomicInteger();
        AtomicInteger peeked = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            peeked.set(Reaction.pause(hidden::value));
            RuntimeException error = assertThrows(RuntimeException.class, () -> Reaction.pause(() -> {
                throw new RuntimeException("x");
            }));
            assertEquals("x", error.getMessage());
            tracked.value();
        });
        clock.drain();
        assertEquals(1, peeked.get());
        assertEquals(0, errors.size());
        hidden.setValue(5);
        clock.drain();
        assertEquals(1, runs.get());
        tracked.setValue(1);
        clock.drain();
        assertEquals(2, runs.get());
    }

    @Test
    void nestsPausesAndEndsAnUndisposedPauseWithTheRun() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> inner = new Register<>(0);
        Register<Integer> outer = new Register<>(0);
        AtomicInteger runs = new AtomicInteger();
        Reaction reaction = reactor.add(() -> {
            int n = runs.incrementAndGet();
            if (n == 1) {
                Reaction.pause(() -> {
                    Reaction.pause(() -> {});
                    inner.value();
                });
                outer.value();
                return;
            }
            if (n == 2) Reaction.pause();
            else outer.value();
        });
        clock.drain();
        inner.setValue(1);
        clock.drain();
        assertEquals(1, runs.get());
        outer.setValue(1);
        clock.drain();
        assertEquals(2, runs.get());
        reaction.trigger();
        clock.drain();
        assertEquals(3, runs.get());
        outer.setValue(2);
        clock.drain();
        assertEquals(4, runs.get());

        AtomicBoolean laterRecording = new AtomicBoolean();
        reactor.add(() -> laterRecording.set(Reaction.isRecording()));
        clock.drain();
        assertTrue(laterRecording.get());
    }

    @Test
    void doesNothingOutsideAReaction() {
        PauseScope scope = Reaction.pause();
        scope.close();
        scope.close();
        assertEquals(7, Reaction.pause(() -> 7));
        assertFalse(Reaction.isRecording());
        Reaction.runAfter(10);
        Reaction.runNotBefore(10);
        assertEquals(0, errors.size());
    }

    @Test
    void stillTriggersWritesMadeWhilePaused() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> reg = new Register<>(0);
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            int value = reg.value();
            Reaction.pause(() -> {
                if (value == 0) reg.setValue(1);
            });
        });
        clock.drain();
        assertEquals(1, reg.value());
        assertEquals(2, runs.get());
    }

    @Test
    void treatsANullLambdaAsEmptyAndIgnoresNullActions() {
        Scheduler scheduler = new Scheduler("s", clock);
        Reactor reactor = new Reactor(scheduler);
        AtomicInteger runs = new AtomicInteger();
        Reaction reaction = reactor.add(() -> runs.incrementAndGet());
        // Java cannot pass a null lambda that is distinguishable from an empty one at the type level
        // in the same way, but add(null) is accepted as an empty reaction.
        Reaction empty = reactor.add(null);
        scheduler.queue(null);
        scheduler.queue(null, 10);
        reactor.queue(null);
        clock.drain();
        assertNotNull(empty);
        assertEquals(1, runs.get());
        assertEquals(0, errors.size());
    }

    @Test
    void detachesADisposedReactionIncludingARunThatWasAlreadyQueued() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> a = new Register<>(0);
        Register<Integer> b = new Register<>(0);
        AtomicInteger runs = new AtomicInteger();
        Reaction reaction = reactor.add(() -> {
            runs.incrementAndGet();
            a.value();
            b.value();
        });
        clock.drain();
        reaction.trigger();
        reaction.dispose();
        reaction.dispose();
        reaction.trigger();
        reaction.trigger(50);
        reaction.suspend(50);
        clock.drain();
        clock.advance(100);
        assertEquals(1, runs.get());
        a.setValue(1);
        b.setValue(1);
        clock.drain();
        assertEquals(1, runs.get());
        assertTrue(reaction.isDisposed());
    }

    @Test
    void finishesARunThatDisposesItselfAndIgnoresReadsAfterThat() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> a = new Register<>(0);
        Register<Integer> b = new Register<>(0);
        AtomicInteger runs = new AtomicInteger();
        AtomicReference<Reaction> self = new AtomicReference<>();
        self.set(reactor.add(() -> {
            a.value();
            self.get().dispose();
            b.value();
            runs.incrementAndGet();
        }));
        clock.drain();
        assertEquals(1, runs.get());
        a.setValue(1);
        b.setValue(1);
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void keepsRegistersReadBeforeAnExceptionAndKeepsTheLoopGoing() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> a = new Register<>(0);
        Register<Integer> b = new Register<>(0);
        AtomicBoolean fail = new AtomicBoolean(true);
        AtomicInteger runs = new AtomicInteger();
        AtomicInteger other = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            a.value();
            if (fail.get()) throw new RuntimeException("boom");
            b.value();
        });
        reactor.add(other::incrementAndGet);
        clock.drain();
        assertEquals(1, runs.get());
        assertEquals(1, other.get());
        assertEquals(1, errors.size());
        assertEquals("boom", errors.get(0).getMessage());
        b.setValue(1);
        clock.drain();
        assertEquals(1, runs.get());
        a.setValue(1);
        clock.drain();
        assertEquals(2, runs.get());
        fail.set(false);
        a.setValue(2);
        clock.drain();
        b.setValue(2);
        clock.drain();
        assertEquals(4, runs.get());
    }

    @Test
    void logsAQueuedActionAndContinuesWithTheNextItem() {
        Scheduler scheduler = new Scheduler("s", clock);
        AtomicBoolean ran = new AtomicBoolean();
        scheduler.queue(() -> {
            throw new RuntimeException("action");
        });
        scheduler.queue(() -> ran.set(true));
        clock.drain();
        assertTrue(ran.get());
        assertEquals("action", errors.get(0).getMessage());
    }

    @Test
    void disposesEveryReactionOnClearAndOnReactorDispose() {
        Scheduler scheduler = new Scheduler("s", clock);
        Reactor reactor = new Reactor(scheduler);
        Register<Integer> reg = new Register<>(0);
        AtomicInteger first = new AtomicInteger();
        AtomicInteger second = new AtomicInteger();
        reactor.add(() -> {
            first.incrementAndGet();
            reg.value();
        });
        clock.drain();
        reactor.clear();
        reg.setValue(1);
        clock.drain();
        assertEquals(1, first.get());
        reactor.add(() -> {
            second.incrementAndGet();
            reg.value();
        });
        clock.drain();
        reactor.dispose();
        reactor.dispose();
        reg.setValue(2);
        clock.drain();
        assertEquals(1, second.get());
        assertNull(reactor.add(() -> {}));
        assertTrue(reactor.isDisposed());
    }
}
