package org.fluorine.collections;

import static org.junit.jupiter.api.Assertions.*;

import java.util.List;
import java.util.concurrent.atomic.AtomicInteger;
import org.fluorine.FakeClock;
import org.fluorine.Reactor;
import org.fluorine.Scheduler;
import org.junit.jupiter.api.Test;

class ReactiveArrayTest {

    @Test
    void perIndexSubscriptionsEqualityNaNAndDiff() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        ReactiveArray<Double> arr = new ReactiveArray<>(List.of(1.0, Double.NaN, 0.0));
        assertEquals(3, arr.length());

        AtomicInteger r0 = new AtomicInteger();
        AtomicInteger r1 = new AtomicInteger();
        AtomicInteger r2 = new AtomicInteger();
        rx.add(() -> { arr.get(0); r0.incrementAndGet(); });
        rx.add(() -> { arr.get(1); r1.incrementAndGet(); });
        rx.add(() -> { arr.get(2); r2.incrementAndGet(); });
        clock.drain();

        // NaN == NaN -> no change
        assertFalse(arr.set(1, Double.NaN));
        // -0.0 != 0.0 -> change
        assertTrue(arr.set(2, -0.0));
        clock.drain();
        assertEquals(1, r0.get());
        assertEquals(1, r1.get());
        assertEquals(2, r2.get());

        var v1 = arr.value();
        arr.fill(9.0);
        var v2 = arr.value();
        assertEquals(3, v2.diff(v1).size());
        assertEquals(9.0, arr.get(0));
        assertThrows(IndexOutOfBoundsException.class, () -> arr.get(-1));
        assertThrows(IndexOutOfBoundsException.class, () -> arr.get(3));
        s.shutdown();
        clock.drain();
    }
}
