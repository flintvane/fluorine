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

/** Case-by-case port of {@code js/test/execute.test.js}. */
class ExecuteParityTest {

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

    private static void execute(Reaction reaction) {
        reaction.scheduler().execute(reaction);
    }

    @Test
    void runsInlineAndReturnsBeforeQueuedWork() {
        Scheduler s = new Scheduler("s", clock);
        Reactor reactor = new Reactor(s);
        List<String> order = new ArrayList<>();
        AtomicBoolean record = new AtomicBoolean();
        Reaction other = reactor.add(() -> {
            if (record.get()) order.add("other");
        });
        Reaction reaction = reactor.add(() -> {
            if (record.get()) order.add("inline");
        });
        clock.drain();
        record.set(true);
        other.trigger();
        execute(reaction);
        assertEquals(List.of("inline"), order);
        clock.drain();
        assertEquals(List.of("inline", "other"), order);
    }

    @Test
    void runsInsideAPausedReactionAndRestoresTheOuterPause() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        AtomicInteger innerRuns = new AtomicInteger();
        Reaction inner = reactor.add(innerRuns::incrementAndGet);
        AtomicInteger before = new AtomicInteger(-1);
        AtomicInteger after = new AtomicInteger(-1);
        AtomicReference<Reaction> currentAfter = new AtomicReference<>();
        AtomicBoolean recordingAfter = new AtomicBoolean(true);
        AtomicBoolean done = new AtomicBoolean();
        Reaction outer = reactor.add(() -> {
            if (done.get()) return;
            done.set(true);
            before.set(innerRuns.get());
            Reaction.pause(() -> {
                execute(inner);
                after.set(innerRuns.get());
                currentAfter.set(Reaction.current());
                recordingAfter.set(Reaction.isRecording());
            });
        });
        clock.drain();
        assertEquals(1, before.get());
        assertEquals(2, after.get());
        assertSame(outer, currentAfter.get());
        assertFalse(recordingAfter.get());
        clock.drain();
        assertEquals(2, innerRuns.get());
    }

    @Test
    void refusesToRunWhileAnotherReactionIsRecording() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        AtomicInteger targetRuns = new AtomicInteger();
        Reaction target = reactor.add(targetRuns::incrementAndGet);
        AtomicReference<Throwable> caught = new AtomicReference<>();
        AtomicInteger after = new AtomicInteger(-1);
        AtomicBoolean done = new AtomicBoolean();
        reactor.add(() -> {
            if (done.get()) return;
            done.set(true);
            try {
                execute(target);
            } catch (Throwable error) {
                caught.set(error);
            }
            after.set(targetRuns.get());
        });
        clock.drain();
        assertEquals(1, targetRuns.get());
        assertEquals(1, after.get());
        assertInstanceOf(ReactiveException.class, caught.get());
        assertEquals(0, errors.size());
    }

    @Test
    void refusesToRunWhileAnotherSchedulerIsCurrent() {
        Reactor home = new Reactor(new Scheduler("home", clock));
        Reactor other = new Reactor(new Scheduler("other", clock));
        AtomicInteger runs = new AtomicInteger();
        Reaction reaction = home.add(runs::incrementAndGet);
        clock.drain();
        AtomicReference<Throwable> caught = new AtomicReference<>();
        other.add(() -> {
            try {
                execute(reaction);
            } catch (Throwable error) {
                caught.set(error);
            }
        });
        clock.drain();
        assertInstanceOf(ReactiveException.class, caught.get());
        assertEquals(1, runs.get());
    }

    @Test
    void doesNothingOnceShutdownHasBegun() {
        Scheduler scheduler = new Scheduler("s", clock);
        Reactor reactor = new Reactor(scheduler);
        AtomicInteger runs = new AtomicInteger();
        Reaction reaction = reactor.add(runs::incrementAndGet);
        clock.drain();
        AtomicBoolean finishing = new AtomicBoolean();
        AtomicReference<Throwable> caught = new AtomicReference<>(new RuntimeException("not called"));
        AtomicInteger after = new AtomicInteger(-1);
        scheduler.queue(() -> {
            scheduler.shutdown();
            finishing.set(scheduler.isFinishing());
            try {
                execute(reaction);
                caught.set(null);
            } catch (Throwable error) {
                caught.set(error);
            }
            after.set(runs.get());
        });
        clock.drain();
        assertTrue(finishing.get());
        assertNull(caught.get());
        assertEquals(1, after.get());
        assertEquals(0, errors.size());
    }

    @Test
    void recordsReadsLogsExceptionsAndStartsUnpaused() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> reg = new Register<>(0);
        AtomicInteger runs = new AtomicInteger();
        AtomicBoolean recording = new AtomicBoolean();
        AtomicBoolean armed = new AtomicBoolean();
        Reaction reaction = reactor.add(() -> {
            runs.incrementAndGet();
            if (!armed.get()) return;
            recording.set(Reaction.isRecording());
            reg.value();
            throw new RuntimeException("inline");
        });
        clock.drain();
        errors.clear();
        armed.set(true);
        assertDoesNotThrow(() -> execute(reaction));
        assertEquals(2, runs.get());
        assertTrue(recording.get());
        assertEquals(1, errors.size());
        assertNull(Reaction.current());
        reg.setValue(1);
        clock.drain();
        assertEquals(3, runs.get());
    }

    @Test
    void restoresTheOuterReactionAfterAnInnerException() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        AtomicBoolean armed = new AtomicBoolean();
        Reaction inner = reactor.add(() -> {
            if (armed.get()) throw new RuntimeException("inner");
        });
        clock.drain();
        errors.clear();
        AtomicReference<Reaction> currentAfter = new AtomicReference<>();
        AtomicBoolean recordingAfter = new AtomicBoolean(true);
        AtomicBoolean done = new AtomicBoolean();
        Reaction outer = reactor.add(() -> {
            if (done.get()) return;
            done.set(true);
            armed.set(true);
            Reaction.pause(() -> {
                assertDoesNotThrow(() -> execute(inner));
                currentAfter.set(Reaction.current());
                recordingAfter.set(Reaction.isRecording());
            });
        });
        clock.drain();
        assertSame(outer, currentAfter.get());
        assertFalse(recordingAfter.get());
        assertEquals(1, errors.size());
    }

    @Test
    void mergesANestedRunOfTheSameReactionIntoTheOuterRun() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> a = new Register<>(0);
        Register<Integer> b = new Register<>(0);
        Register<Integer> c = new Register<>(0);
        AtomicInteger runs = new AtomicInteger();
        AtomicInteger stage = new AtomicInteger();
        AtomicReference<Reaction> ref = new AtomicReference<>();
        Reaction reaction = reactor.add(() -> {
            runs.incrementAndGet();
            int st = stage.get();
            if (st == 0) {
                c.value();
            } else if (st == 1) {
                a.value();
                Reaction.pause(() -> {
                    stage.set(2);
                    execute(ref.get());
                    stage.set(1);
                });
            } else if (st == 2) {
                b.value();
            } else {
                a.value();
                b.value();
            }
        });
        ref.set(reaction);
        clock.drain();
        assertEquals(1, runs.get());
        stage.set(1);
        execute(reaction);
        assertEquals(3, runs.get());
        stage.set(3);
        c.setValue(1);
        clock.drain();
        assertEquals(3, runs.get());
        b.setValue(1);
        clock.drain();
        assertEquals(4, runs.get());
        a.setValue(1);
        clock.drain();
        assertEquals(5, runs.get());
    }

    @Test
    void keepsADifferentInlineReactionsReadsSeparate() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> x = new Register<>(0);
        Register<Integer> y = new Register<>(0);
        AtomicInteger innerRuns = new AtomicInteger();
        AtomicBoolean readY = new AtomicBoolean();
        Reaction inner = reactor.add(() -> {
            innerRuns.incrementAndGet();
            if (readY.get()) y.value();
        });
        AtomicInteger outerRuns = new AtomicInteger();
        AtomicBoolean nest = new AtomicBoolean();
        reactor.add(() -> {
            outerRuns.incrementAndGet();
            x.value();
            if (nest.get()) {
                nest.set(false);
                Reaction.pause(() -> {
                    readY.set(true);
                    execute(inner);
                });
            }
        });
        clock.drain();
        assertEquals(1, outerRuns.get());
        assertEquals(1, innerRuns.get());
        nest.set(true);
        clock.drain();
        assertEquals(1, outerRuns.get());
        nest.set(true);
        x.setValue(1);
        clock.drain();
        assertEquals(2, outerRuns.get());
        assertEquals(2, innerRuns.get());
        y.setValue(1);
        clock.drain();
        assertEquals(3, innerRuns.get());
        assertEquals(2, outerRuns.get());
    }

    @Test
    void runsTheLambdaOncePerNestedCallAndQueuesOneRunAfterTheOutermost() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        AtomicInteger runs = new AtomicInteger();
        AtomicInteger depth = new AtomicInteger();
        AtomicReference<Reaction> ref = new AtomicReference<>();
        Reaction reaction = reactor.add(() -> {
            runs.incrementAndGet();
            if (depth.get() > 0) {
                depth.decrementAndGet();
                Reaction.pause(() -> execute(ref.get()));
                depth.incrementAndGet();
            }
        });
        ref.set(reaction);
        clock.drain();
        depth.set(2);
        execute(reaction);
        assertEquals(4, runs.get());

        runs.set(0);
        AtomicInteger stage = new AtomicInteger();
        AtomicBoolean nestedOnce = new AtomicBoolean();
        AtomicReference<Reaction> againRef = new AtomicReference<>();
        Reaction again = reactor.add(() -> {
            runs.incrementAndGet();
            if (stage.get() == 1 && !nestedOnce.get()) {
                nestedOnce.set(true);
                Reaction.pause(() -> {
                    stage.set(2);
                    execute(againRef.get());
                    stage.set(1);
                });
                stage.set(0);
            } else if (stage.get() == 2) {
                againRef.get().trigger();
            }
        });
        againRef.set(again);
        clock.drain();
        assertEquals(1, runs.get());
        stage.set(1);
        execute(again);
        assertEquals(3, runs.get());
        clock.drain();
        assertEquals(4, runs.get());
        clock.drain();
        assertEquals(4, runs.get());
    }

    @Test
    void replacesAWaitingRunThenALaterTriggerQueuesOneNewRun() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        AtomicInteger runs = new AtomicInteger();
        Reaction reaction = reactor.add(runs::incrementAndGet);
        clock.drain();
        reaction.trigger();
        execute(reaction);
        assertEquals(2, runs.get());
        clock.drain();
        assertEquals(2, runs.get());
        execute(reaction);
        reaction.trigger();
        reaction.trigger();
        assertEquals(3, runs.get());
        clock.drain();
        assertEquals(4, runs.get());
    }

    @Test
    void runsNothingWhenTheReactionIsDisposed() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        AtomicInteger runs = new AtomicInteger();
        Reaction reaction = reactor.add(runs::incrementAndGet);
        clock.drain();
        reaction.dispose();
        clock.drain();
        assertDoesNotThrow(() -> execute(reaction));
        clock.drain();
        assertEquals(1, runs.get());
        assertEquals(0, errors.size());
    }
}
