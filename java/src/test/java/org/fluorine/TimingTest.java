package org.fluorine;

import static org.junit.jupiter.api.Assertions.*;

import java.time.Duration;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.atomic.AtomicInteger;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.Test;

class TimingTest {

    @AfterEach
    void cleanup() {
        Scheduler.setDefault(null);
        Scheduler.setClock(null);
    }

    @Test
    void queueAndTriggerRespectDelaysAndEarliestDueFirst() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        List<String> log = new ArrayList<>();

        s.queue(() -> log.add("30ms"), 30);
        s.queue(() -> log.add("10ms"), Duration.ofMillis(10));
        s.queue(() -> log.add("10ms-b"), 10);
        s.queue(() -> log.add("0ms"), 0);

        clock.drain();
        assertEquals(List.of("0ms"), log);

        clock.advance(9);
        assertEquals(List.of("0ms"), log);

        clock.advance(1);
        assertEquals(List.of("0ms", "10ms", "10ms-b"), log);

        clock.advance(20);
        assertEquals(List.of("0ms", "10ms", "10ms-b", "30ms"), log);
        s.shutdown();
        clock.drain();
    }

    @Test
    void laterTriggerCanOnlyMoveRunEarlier() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        List<Double> times = new ArrayList<>();

        Reaction r = rx.add(() -> times.add(clock.now()));
        clock.drain();
        assertEquals(List.of(0.0), times);

        r.trigger(100);
        r.trigger(40);
        r.trigger(80); // later than 40 -> ignored

        clock.advance(39);
        assertEquals(1, times.size());
        clock.advance(1);
        assertEquals(List.of(0.0, 40.0), times);
        clock.advance(100);
        assertEquals(2, times.size());
        s.shutdown();
        clock.drain();
    }

    @Test
    void runNotBeforeHoldsTriggersAndTriggerDuringHoldStillCounts() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<Integer> reg = new Register<>(0);
        List<String> log = new ArrayList<>();

        Reaction r = rx.add(() -> log.add(clock.now() + ":" + reg.value()));
        clock.drain();
        assertEquals(List.of("0.0:0"), log);

        r.suspend(50); // hold, and queue a run at the end of the hold
        clock.advance(20);
        assertEquals(1, log.size()); // not triggered yet

        reg.setValue(1); // triggers at t=20, held until t=50
        clock.advance(29);
        assertEquals(1, log.size());

        clock.advance(1);
        assertEquals(List.of("0.0:0", "50.0:1"), log);
        s.shutdown();
        clock.drain();
    }

    @Test
    void suspendCombinesRunNotBeforeAndTrigger() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        List<Double> times = new ArrayList<>();

        Reaction r = rx.add(() -> times.add(clock.now()));
        clock.drain();

        r.suspend(Duration.ofMillis(60));
        r.trigger(); // immediate trigger still held until 60ms
        clock.advance(59);
        assertEquals(1, times.size());
        clock.advance(1);
        assertEquals(List.of(0.0, 60.0), times);
        s.shutdown();
        clock.drain();
    }

    @Test
    void negativeOrNonFiniteDelayThrows() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        assertThrows(ReactiveException.class, () -> s.queue(() -> {}, -1));
        assertThrows(ReactiveException.class, () -> s.queue(() -> {}, Double.NaN));
        assertThrows(ReactiveException.class, () -> s.queue(() -> {}, Duration.ofMillis(-5)));
        assertThrows(IllegalArgumentException.class, () -> clock.advance(-1));
        s.shutdown();
        clock.drain();
    }
}
