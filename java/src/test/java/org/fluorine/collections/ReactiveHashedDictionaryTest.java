package org.fluorine.collections;

import static org.junit.jupiter.api.Assertions.*;

import java.util.Map;
import java.util.concurrent.atomic.AtomicInteger;
import org.fluorine.FakeClock;
import org.fluorine.Reactor;
import org.fluorine.Scheduler;
import org.junit.jupiter.api.Test;

class ReactiveHashedDictionaryTest {

    @Test
    void hashedDictionaryFineGrainedSignalsCustomHashAndDiff() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        ReactiveHashedDictionary<String, Integer> dict = new ReactiveHashedDictionary<>(
                Map.of("k1", 1, "k2", 2), k -> 13, String::equalsIgnoreCase, null);

        AtomicInteger k1Runs = new AtomicInteger();
        AtomicInteger k2Runs = new AtomicInteger();
        rx.add(() -> { dict.get("K1"); k1Runs.incrementAndGet(); });
        rx.add(() -> { dict.get("k2"); k2Runs.incrementAndGet(); });
        clock.drain();

        var v1 = dict.value();
        assertFalse(dict.set("K1", 1));
        assertTrue(dict.set("k1", 10));
        clock.drain();
        assertEquals(2, k1Runs.get());
        assertEquals(1, k2Runs.get());

        dict.set("k3", 3);
        dict.remove("k2");
        var v2 = dict.value();
        var diff = v2.diff(v1);
        assertEquals(3, diff.size());
        assertTrue(diff.stream().anyMatch(d -> d.kind() == ChangeKind.UPDATED && d.newValue() == 10));
        assertTrue(diff.stream().anyMatch(d -> d.kind() == ChangeKind.ADDED && "k3".equals(d.key())));
        assertTrue(diff.stream().anyMatch(d -> d.kind() == ChangeKind.REMOVED && "k2".equals(d.key())));

        dict.clear();
        assertTrue(dict.isEmpty());
        s.shutdown();
        clock.drain();
    }
}
