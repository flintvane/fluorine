package org.fluorine.collections;

import static org.junit.jupiter.api.Assertions.*;

import java.util.List;
import java.util.concurrent.atomic.AtomicInteger;
import org.fluorine.FakeClock;
import org.fluorine.Reactor;
import org.fluorine.Scheduler;
import org.junit.jupiter.api.Test;

class ReactiveHashedSetTest {

    @Test
    void hashedSetFineGrainedSignalsCustomHashCollisionsAndDiff() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        // Deliberately collide all hashes to exercise Collision nodes through the reactive API
        ReactiveHashedSet<String> set = new ReactiveHashedSet<>(
                List.of("a", "b"), k -> 7, String::equalsIgnoreCase);

        AtomicInteger hasA = new AtomicInteger();
        AtomicInteger hasC = new AtomicInteger();
        rx.add(() -> { set.contains("A"); hasA.incrementAndGet(); });
        rx.add(() -> { set.contains("c"); hasC.incrementAndGet(); });
        clock.drain();

        assertFalse(set.add("A")); // equal case-insensitively
        var v1 = set.value();
        assertTrue(set.add("c"));
        clock.drain();
        assertEquals(1, hasA.get());
        assertEquals(2, hasC.get());

        assertTrue(set.remove("b"));
        var v2 = set.value();
        var diff = v2.diff(v1);
        assertEquals(2, diff.size());
        assertTrue(diff.stream().anyMatch(d -> d.kind() == ChangeKind.ADDED && "c".equals(d.element())));
        assertTrue(diff.stream().anyMatch(d -> d.kind() == ChangeKind.REMOVED && "b".equals(d.element())));

        set.clear();
        assertTrue(set.isEmpty());
        s.shutdown();
        clock.drain();
    }
}
