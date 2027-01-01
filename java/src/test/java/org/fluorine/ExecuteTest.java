package org.fluorine;

import static org.junit.jupiter.api.Assertions.*;

import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.concurrent.atomic.AtomicReference;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.Test;

class ExecuteTest {

    @AfterEach
    void cleanup() {
        Scheduler.setDefault(null);
        Scheduler.setClock(null);
        Reactive.setUnhandledException(null);
    }

    @Test
    void runsInlineBeforeQueuedWorkAndRefusesWhileRecordingOrOtherScheduler() {
        FakeClock clock = new FakeClock();
        Scheduler s1 = new Scheduler("s1", clock);
        Scheduler s2 = new Scheduler("s2", clock);
        Reactor rx1 = new Reactor(s1);
        Reactor rx2 = new Reactor(s2);
        List<String> log = new ArrayList<>();

        Reaction target = rx1.add(() -> log.add("target"));
        s1.queue(() -> log.add("queued"));
        s1.execute(target);
        log.add("after-execute");
        clock.drain();
        assertEquals(List.of("target", "after-execute", "queued"), log);

        // Refuses while another reaction is recording
        AtomicReference<Throwable> err = new AtomicReference<>();
        rx1.add(() -> {
            try {
                s1.execute(target);
            } catch (Throwable t) {
                err.set(t);
            }
        });
        clock.drain();
        assertInstanceOf(ReactiveException.class, err.get());

        // Refuses while another scheduler is current
        AtomicReference<Throwable> otherErr = new AtomicReference<>();
        rx2.add(() -> {
            try {
                s1.execute(target);
            } catch (Throwable t) {
                otherErr.set(t);
            }
        });
        clock.drain();
        assertInstanceOf(ReactiveException.class, otherErr.get());

        s1.shutdown();
        s2.shutdown();
        clock.drain();
    }

    @Test
    void runsInsidePausedReactionAndRestoresOuterPauseAndReactionAfterException() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        List<Throwable> reported = new ArrayList<>();
        Reactive.setUnhandledException(reported::add);

        Register<Integer> innerReg = new Register<>(0);
        Register<Integer> outerReg = new Register<>(0);
        AtomicInteger innerRuns = new AtomicInteger();

        Reaction inner = rx.add(() -> {
            assertTrue(Reaction.isRecording());
            innerReg.value();
            if (innerRuns.incrementAndGet() == 2) {
                throw new RuntimeException("inner-boom");
            }
        });
        clock.drain();
        assertEquals(1, innerRuns.get());

        AtomicInteger outerRuns = new AtomicInteger();
        rx.add(() -> {
            outerRuns.incrementAndGet();
            Reaction outerMe = Reaction.current();
            try (PauseScope p = Reaction.pause()) {
                s.execute(inner); // throws on 2nd run, logged not thrown
                assertFalse(Reaction.isRecording());
                assertSame(outerMe, Reaction.current());
            }
            assertTrue(Reaction.isRecording());
            outerReg.value();
        });
        clock.drain();
        assertEquals(1, outerRuns.get());
        assertEquals(2, innerRuns.get());
        assertEquals(1, reported.size());

        // Inner recorded innerReg; outer did not
        innerReg.setValue(1);
        clock.drain();
        assertEquals(3, innerRuns.get());
        assertEquals(1, outerRuns.get());

        outerReg.setValue(1);
        clock.drain();
        assertEquals(2, outerRuns.get());
        s.shutdown();
        clock.drain();
    }

    @Test
    void nestedSelfExecuteMergesIntoOuterRunAndRunsEachTime() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<Integer> a = new Register<>(0);
        Register<Integer> b = new Register<>(0);
        AtomicInteger depth = new AtomicInteger();
        AtomicInteger calls = new AtomicInteger();
        AtomicReference<Reaction> selfRef = new AtomicReference<>();

        Reaction r = rx.add(() -> {
            calls.incrementAndGet();
            if (depth.get() == 0) {
                a.value();
                depth.incrementAndGet();
                try (PauseScope p = Reaction.pause()) {
                    s.execute(selfRef.get());
                }
                depth.decrementAndGet();
            } else {
                b.value();
            }
        });
        selfRef.set(r);
        clock.drain();
        assertEquals(2, calls.get());

        // Both a (from outer) and b (from nested inner) remain subscribed
        a.setValue(1);
        clock.drain();
        assertEquals(4, calls.get());

        b.setValue(1);
        clock.drain();
        assertEquals(6, calls.get());
        s.shutdown();
        clock.drain();
    }

    @Test
    void executeReplacesWaitingRunAndDoesNothingWhenDisposedOrShutdown() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<Integer> a = new Register<>(0);
        AtomicInteger runs = new AtomicInteger();

        Reaction r = rx.add(() -> {
            a.value();
            runs.incrementAndGet();
        });
        clock.drain();
        assertEquals(1, runs.get());

        a.setValue(1); // queues r
        s.execute(r);  // runs immediately and unschedules waiting run
        assertEquals(2, runs.get());
        clock.drain();
        assertEquals(2, runs.get());

        // Later trigger queues one new run
        a.setValue(2);
        clock.drain();
        assertEquals(3, runs.get());

        // Disposed reaction does nothing
        r.dispose();
        s.execute(r);
        assertEquals(3, runs.get());

        // After shutdown, execute does nothing
        Reaction r2 = rx.add(() -> runs.incrementAndGet());
        s.shutdown();
        s.execute(r2);
        clock.drain();
        assertEquals(3, runs.get());
    }
}
