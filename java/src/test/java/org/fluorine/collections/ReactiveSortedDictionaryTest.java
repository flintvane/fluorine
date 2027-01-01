package org.fluorine.collections;

import static org.junit.jupiter.api.Assertions.*;

import java.util.Comparator;
import java.util.List;
import java.util.Map;
import java.util.concurrent.atomic.AtomicInteger;
import org.fluorine.FakeClock;
import org.fluorine.Reactor;
import org.fluorine.Scheduler;
import org.junit.jupiter.api.Test;

class ReactiveSortedDictionaryTest {

    @Test
    void sortedKeysFineGrainedSignalsAndDiff() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        ReactiveSortedDictionary<String, Integer> dict = new ReactiveSortedDictionary<>(
                Map.of("c", 3, "a", 1, "b", 2));
        assertEquals(List.of("a", "b", "c"), dict.value().keys());
        assertEquals("b", dict.value().atIndex(1).key());

        AtomicInteger bRuns = new AtomicInteger();
        AtomicInteger cRuns = new AtomicInteger();
        rx.add(() -> { dict.get("b"); bRuns.incrementAndGet(); });
        rx.add(() -> { dict.get("c"); cRuns.incrementAndGet(); });
        clock.drain();

        var v1 = dict.value();
        assertTrue(dict.set("b", 20));
        assertFalse(dict.set("b", 20));
        clock.drain();
        assertEquals(2, bRuns.get());
        assertEquals(1, cRuns.get());

        dict.set("d", 4);
        dict.remove("a");
        var v2 = dict.value();
        var diff = v2.diff(v1);
        assertEquals(3, diff.size());
        assertEquals(ChangeKind.REMOVED, diff.get(0).kind());
        assertEquals("a", diff.get(0).key());
        assertEquals(ChangeKind.UPDATED, diff.get(1).kind());
        assertEquals("b", diff.get(1).key());
        assertEquals(ChangeKind.ADDED, diff.get(2).kind());
        assertEquals("d", diff.get(2).key());

        // Custom comparator
        ReactiveSortedDictionary<String, Integer> rev = new ReactiveSortedDictionary<>(
                Map.of("a", 1, "z", 2), Comparator.reverseOrder(), null);
        assertEquals(List.of("z", "a"), rev.value().keys());
        rev.clear();
        assertTrue(rev.isEmpty());
        s.shutdown();
        clock.drain();
    }
}
