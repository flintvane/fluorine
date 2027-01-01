package org.fluorine;

import static org.junit.jupiter.api.Assertions.*;

import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.atomic.AtomicInteger;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.Test;

class WhenTest {

    @AfterEach
    void cleanup() {
        Scheduler.setDefault(null);
        Scheduler.setClock(null);
        Reactive.setUnhandledException(null);
    }

    @Test
    void firstCheckIsQueuedNeverInlineAndFiresOncePaused() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<Integer> x = new Register<>(0);
        Register<Integer> extra = new Register<>(0);
        List<String> log = new ArrayList<>();

        rx.when(() -> x.value() >= 5, () -> {
            assertFalse(Reaction.isRecording());
            extra.value(); // read while paused
            log.add("fired:" + x.value());
        });
        log.add("after-when");
        clock.drain();
        assertEquals(List.of("after-when"), log);

        x.setValue(3);
        clock.drain();
        assertEquals(List.of("after-when"), log);

        x.setValue(5);
        clock.drain();
        assertEquals(List.of("after-when", "fired:5"), log);

        // Further changes do not re-fire
        x.setValue(6);
        extra.setValue(1);
        clock.drain();
        assertEquals(List.of("after-when", "fired:5"), log);
        s.shutdown();
        clock.drain();
    }

    @Test
    void alreadyTrueConditionStillRunsQueued() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        List<String> log = new ArrayList<>();

        rx.when(() -> true, () -> log.add("fired"));
        log.add("registered");
        clock.drain();
        assertEquals(List.of("registered", "fired"), log);
        s.shutdown();
        clock.drain();
    }

    @Test
    void disposingReactorBeforeConditionMetCancelsWhen() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<Boolean> ready = new Register<>(false);
        AtomicInteger fired = new AtomicInteger();

        rx.when(ready::value, fired::incrementAndGet);
        clock.drain();
        rx.dispose();

        ready.setValue(true);
        clock.drain();
        assertEquals(0, fired.get());
        s.shutdown();
        clock.drain();
    }

    @Test
    void exceptionInConditionIsReportedAndWaitRemainsActive() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<Integer> state = new Register<>(0);
        List<Throwable> errors = new ArrayList<>();
        Reactive.setUnhandledException(errors::add);
        AtomicInteger fired = new AtomicInteger();

        rx.when(() -> {
            int v = state.value();
            if (v == 1) {
                throw new RuntimeException("cond-boom");
            }
            return v == 2;
        }, fired::incrementAndGet);
        clock.drain();

        state.setValue(1);
        clock.drain();
        assertEquals(1, errors.size());
        assertEquals(0, fired.get());

        state.setValue(2);
        clock.drain();
        assertEquals(1, fired.get());
        s.shutdown();
        clock.drain();
    }
}
