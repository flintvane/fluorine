package org.fluorine.collections;

import static org.junit.jupiter.api.Assertions.*;

import java.util.Comparator;
import java.util.List;
import java.util.concurrent.atomic.AtomicInteger;
import org.fluorine.FakeClock;
import org.fluorine.Reactor;
import org.fluorine.Scheduler;
import org.junit.jupiter.api.Test;

class ReactiveSortedSetTest {

    @Test
    void sortedOrderIndexedAccessFineGrainedSignalsAndDiff() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        ReactiveSortedSet<Integer> set = new ReactiveSortedSet<>(List.of(30, 10, 20));
        assertEquals(List.of(10, 20, 30), set.value().items());
        assertEquals(20, set.atIndex(1));

        AtomicInteger has20 = new AtomicInteger();
        AtomicInteger has99 = new AtomicInteger();
        rx.add(() -> { set.contains(20); has20.incrementAndGet(); });
        rx.add(() -> { set.contains(99); has99.incrementAndGet(); });
        clock.drain();

        var v1 = set.value();
        assertTrue(set.add(99));
        assertFalse(set.add(99));
        clock.drain();
        assertEquals(1, has20.get());
        assertEquals(2, has99.get());

        assertTrue(set.remove(10));
        var v2 = set.value();
        assertEquals(List.of(10, 20, 30), v1.items());
        assertEquals(List.of(20, 30, 99), v2.items());

        var diff = v2.diff(v1);
        assertEquals(2, diff.size());
        assertEquals(ChangeKind.REMOVED, diff.get(0).kind());
        assertEquals(10, diff.get(0).element());
        assertEquals(ChangeKind.ADDED, diff.get(1).kind());
        assertEquals(99, diff.get(1).element());

        // Custom reverse comparator
        ReactiveSortedSet<Integer> rev = new ReactiveSortedSet<>(List.of(1, 3, 2), Comparator.reverseOrder());
        assertEquals(List.of(3, 2, 1), rev.value().items());
        rev.replaceAll(List.of(5, 4));
        assertEquals(List.of(5, 4), rev.value().items());
        rev.clear();
        assertTrue(rev.isEmpty());
        s.shutdown();
        clock.drain();
    }
}
