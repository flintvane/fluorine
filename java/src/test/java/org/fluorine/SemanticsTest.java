package org.fluorine;

import static org.junit.jupiter.api.Assertions.*;

import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.atomic.AtomicInteger;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.Test;

/**
 * Spec-keyed core semantics tests matching spec/semantics.md.
 */
class SemanticsTest {

    @AfterEach
    void cleanup() {
        Scheduler.setDefault(null);
        Scheduler.setClock(null);
        Reactive.setUnhandledException(null);
    }

    @Test
    void s2_registersTriggerOnlyOnInequalityAndNeverRunInline() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<Integer> r = new Register<>(1);
        List<String> events = new ArrayList<>();
        rx.add(() -> events.add("rx:" + r.value()));
        clock.drain();
        events.clear();

        r.setValue(1);
        clock.drain();
        assertTrue(events.isEmpty());

        r.setValue(2);
        events.add("after-write");
        clock.drain();
        assertEquals(List.of("after-write", "rx:2"), events);
        s.shutdown();
        clock.drain();
    }

    @Test
    void s5_reactorClearDisposesReactionsButKeepsReactorUsable() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<Integer> r = new Register<>(0);
        AtomicInteger r1 = new AtomicInteger();
        AtomicInteger r2 = new AtomicInteger();

        rx.add(() -> { r.value(); r1.incrementAndGet(); });
        clock.drain();
        assertEquals(1, r1.get());

        rx.clear();
        assertFalse(rx.isDisposed());
        r.setValue(1);
        clock.drain();
        assertEquals(1, r1.get());

        rx.add(() -> { r.value(); r2.incrementAndGet(); });
        clock.drain();
        assertEquals(1, r2.get());
        s.shutdown();
        clock.drain();
    }

    @Test
    void s7_derivedChainSettlesDeterministically() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<Integer> a = new Register<>(2);
        Register<Integer> b = new Register<>(0);
        Register<Integer> c = new Register<>(0);

        rx.computed(b, () -> a.value() * 3);
        rx.computed(c, () -> b.value() + 1);
        clock.drain();
        assertEquals(6, b.value());
        assertEquals(7, c.value());

        a.setValue(10);
        clock.drain();
        assertEquals(30, b.value());
        assertEquals(31, c.value());
        s.shutdown();
        clock.drain();
    }

    @Test
    void s11_exceptionDoesNotPreventSubscriptionUpdates() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<Boolean> fail = new Register<>(true);
        Register<Integer> afterFail = new Register<>(0);
        List<Throwable> errs = new ArrayList<>();
        Reactive.setUnhandledException(errs::add);
        AtomicInteger runs = new AtomicInteger();

        rx.add(() -> {
            runs.incrementAndGet();
            if (fail.value()) {
                throw new RuntimeException("boom");
            }
            afterFail.value();
        });
        clock.drain();
        assertEquals(1, runs.get());
        assertEquals(1, errs.size());

        // fail was read before throw, so flipping it re-runs the reaction
        fail.setValue(false);
        clock.drain();
        assertEquals(2, runs.get());

        afterFail.setValue(1);
        clock.drain();
        assertEquals(3, runs.get());
        s.shutdown();
        clock.drain();
    }
}
