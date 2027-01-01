package org.fluorine.collections;

import static org.junit.jupiter.api.Assertions.*;

import java.util.List;
import java.util.Map;
import java.util.NoSuchElementException;
import java.util.Optional;
import java.util.concurrent.atomic.AtomicInteger;
import org.fluorine.FakeClock;
import org.fluorine.Reactor;
import org.fluorine.Scheduler;
import org.junit.jupiter.api.Test;

class ReactiveDictionaryTest {

    @Test
    void perKeySubscriptionsMissingKeySubscribesNullKeysAndDiff() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        ReactiveDictionary<String, Integer> dict = new ReactiveDictionary<>(Map.of("a", 1));

        AtomicInteger aRuns = new AtomicInteger();
        AtomicInteger bRuns = new AtomicInteger();
        AtomicInteger sizeRuns = new AtomicInteger();
        rx.add(() -> { dict.get("a"); aRuns.incrementAndGet(); });
        rx.add(() -> {
            bRuns.incrementAndGet();
            try { dict.get("b"); } catch (NoSuchElementException ignored) {}
        });
        rx.add(() -> { dict.size(); sizeRuns.incrementAndGet(); });
        clock.drain();

        // Same value write is a no-op
        assertFalse(dict.set("a", 1));
        clock.drain();
        assertEquals(1, aRuns.get());

        // Adding missing key "b" wakes bRuns and sizeRuns, not aRuns
        assertTrue(dict.set("b", 2));
        clock.drain();
        assertEquals(1, aRuns.get());
        assertEquals(2, bRuns.get());
        assertEquals(2, sizeRuns.get());

        // Updating "a" changes the picture, and size() subscribes to the whole dictionary
        assertTrue(dict.set("a", 10));
        clock.drain();
        assertEquals(2, aRuns.get());
        assertEquals(3, sizeRuns.get());

        // Null key and null value supported
        assertTrue(dict.set(null, null));
        assertTrue(dict.containsKey(null));
        assertNull(dict.get(null));
        assertEquals(Optional.empty(), dict.tryGet("missing"));
        assertEquals(99, dict.getOrDefault("missing", 99));

        var v1 = dict.value();
        dict.remove("b");
        dict.putAll(Map.of("c", 3, "a", 11));
        var v2 = dict.value();
        var diff = v2.diff(v1);
        assertEquals(3, diff.size());
        assertTrue(diff.stream().anyMatch(d -> d.kind() == ChangeKind.REMOVED && "b".equals(d.key())));
        assertTrue(diff.stream().anyMatch(d -> d.kind() == ChangeKind.ADDED && "c".equals(d.key())));
        assertTrue(diff.stream().anyMatch(d -> d.kind() == ChangeKind.UPDATED && "a".equals(d.key()) && d.oldValue() == 10 && d.newValue() == 11));

        dict.replaceAll(Map.of("z", 100));
        assertEquals(List.of("z"), dict.value().keys());
        dict.clear();
        assertTrue(dict.isEmpty());
        s.shutdown();
        clock.drain();
    }
}
