package org.fluorine.collections;

import static org.junit.jupiter.api.Assertions.*;

import java.util.List;
import java.util.concurrent.atomic.AtomicInteger;
import org.fluorine.FakeClock;
import org.fluorine.Reactor;
import org.fluorine.Scheduler;
import org.junit.jupiter.api.Test;

class ReactiveSetTest {

    @Test
    void perElementSubscriptionsNullSupportBulkOpsAndDiff() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        ReactiveSet<String> set = new ReactiveSet<>(List.of("a"));

        AtomicInteger hasA = new AtomicInteger();
        AtomicInteger hasB = new AtomicInteger();
        AtomicInteger sizeRuns = new AtomicInteger();
        rx.add(() -> { set.contains("a"); hasA.incrementAndGet(); });
        rx.add(() -> { set.contains("b"); hasB.incrementAndGet(); });
        rx.add(() -> { set.size(); sizeRuns.incrementAndGet(); });
        clock.drain();

        assertFalse(set.add("a")); // duplicate no-op
        assertTrue(set.add("b"));
        clock.drain();
        assertEquals(1, hasA.get());
        assertEquals(2, hasB.get());
        assertEquals(2, sizeRuns.get());

        assertTrue(set.add(null));
        assertTrue(set.contains(null));
        var v1 = set.value();
        assertTrue(set.remove("a"));
        set.addAll(List.of("c", "d"));
        var v2 = set.value();

        var diff = v2.diff(v1);
        assertEquals(3, diff.size());
        assertTrue(diff.stream().anyMatch(d -> d.kind() == ChangeKind.REMOVED && "a".equals(d.element())));
        assertTrue(diff.stream().anyMatch(d -> d.kind() == ChangeKind.ADDED && "c".equals(d.element())));

        set.replaceAll(List.of("b", "x"));
        assertEquals(2, set.size());
        set.clear();
        assertTrue(set.isEmpty());
        s.shutdown();
        clock.drain();
    }
}
