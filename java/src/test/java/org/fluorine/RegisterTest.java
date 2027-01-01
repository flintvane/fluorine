package org.fluorine;

import static org.junit.jupiter.api.Assertions.*;

import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.atomic.AtomicInteger;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.Test;

class RegisterTest {

    @AfterEach
    void cleanup() {
        Scheduler.setDefault(null);
        Scheduler.setClock(null);
        Reactive.setUnhandledException(null);
    }

    @Test
    void defaultInitialIsNullAndReadsReturnStoredValue() {
        Register<String> r = new Register<>();
        assertNull(r.value());
        assertTrue(r.setValue("hello"));
        assertEquals("hello", r.value());
        assertEquals("hello", r.getValue());
    }

    @Test
    void equalitySkipsIdenticalWritesIncludingNaNAndDistinguishesNegZero() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<Double> d = new Register<>(Double.NaN);
        AtomicInteger runs = new AtomicInteger();
        rx.add(() -> {
            d.value();
            runs.incrementAndGet();
        });
        clock.drain();
        assertEquals(1, runs.get());

        // Writing NaN over NaN does not trigger
        assertFalse(d.setValue(Double.NaN));
        clock.drain();
        assertEquals(1, runs.get());

        // 0.0 -> -0.0 triggers (Java Double.equals distinguishes -0.0 and 0.0)
        assertTrue(d.setValue(0.0));
        clock.drain();
        assertEquals(2, runs.get());
        assertTrue(d.setValue(-0.0));
        clock.drain();
        assertEquals(3, runs.get());
        assertFalse(d.setValue(-0.0));
        clock.drain();
        assertEquals(3, runs.get());
        s.shutdown();
        clock.drain();
    }

    @Test
    void customEqualityControlsChangeDetection() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<String> r = new Register<>("hello", "greeting", String::equalsIgnoreCase);
        AtomicInteger runs = new AtomicInteger();
        rx.add(() -> {
            r.value();
            runs.incrementAndGet();
        });
        clock.drain();
        assertEquals(1, runs.get());

        assertFalse(r.setValue("HELLO"));
        assertEquals("hello", r.value());
        clock.drain();
        assertEquals(1, runs.get());

        assertTrue(r.setValue("world"));
        assertEquals("world", r.value());
        clock.drain();
        assertEquals(2, runs.get());
        s.shutdown();
        clock.drain();
    }

    @Test
    void exchangeReturnsChangedAndOldValueWithoutRecordingRead() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<Integer> r = new Register<>(10);
        AtomicInteger runs = new AtomicInteger();
        rx.add(() -> {
            runs.incrementAndGet();
            if (runs.get() == 1) {
                var res1 = r.exchange(10);
                assertFalse(res1.changed());
                assertEquals(10, res1.oldValue());
                var res2 = r.exchange(20);
                assertTrue(res2.changed());
                assertEquals(10, res2.oldValue());
            }
        });
        clock.drain();
        assertEquals(1, runs.get());

        // Writing again should NOT re-run because exchange did not record a read
        r.setValue(30);
        clock.drain();
        assertEquals(1, runs.get());
        s.shutdown();
        clock.drain();
    }

    @Test
    void signalRecordsReadsAndTriggersWithoutRunningInline() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Signal sig = new Signal("ping");
        assertEquals("ping", sig.name());
        List<String> log = new ArrayList<>();
        rx.add(() -> {
            sig.recordRead();
            log.add("ran");
        });
        clock.drain();
        assertEquals(List.of("ran"), log);

        sig.triggerReactions();
        log.add("after-trigger");
        clock.drain();
        assertEquals(List.of("ran", "after-trigger", "ran"), log);
        s.shutdown();
        clock.drain();
    }
}
