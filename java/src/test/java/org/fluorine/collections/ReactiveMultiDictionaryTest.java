package org.fluorine.collections;

import static org.junit.jupiter.api.Assertions.*;

import java.util.Comparator;
import java.util.List;
import java.util.concurrent.atomic.AtomicInteger;
import org.fluorine.FakeClock;
import org.fluorine.Reactor;
import org.fluorine.Scheduler;
import org.fluorine.collections.CollectionChanges.KeyValue;
import org.junit.jupiter.api.Test;

class ReactiveMultiDictionaryTest {

    @Test
    void keyPairCountSubscriptionsEmptyGroupRemovalAndDiff() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        ReactiveMultiDictionary<String, Integer> md = new ReactiveMultiDictionary<>(
                null, null, null, null, Comparator.naturalOrder(), Comparator.naturalOrder());

        AtomicInteger keyCountRuns = new AtomicInteger();
        AtomicInteger totalCountRuns = new AtomicInteger();
        AtomicInteger keyARuns = new AtomicInteger();
        AtomicInteger pairA1Runs = new AtomicInteger();
        AtomicInteger pairA2Runs = new AtomicInteger();

        rx.add(() -> { md.keyCount(); keyCountRuns.incrementAndGet(); });
        rx.add(() -> { md.totalCount(); totalCountRuns.incrementAndGet(); });
        rx.add(() -> { md.getValues("a"); keyARuns.incrementAndGet(); });
        rx.add(() -> { md.contains("a", 1); pairA1Runs.incrementAndGet(); });
        rx.add(() -> { md.contains("a", 2); pairA2Runs.incrementAndGet(); });
        clock.drain();

        assertTrue(md.add("a", 2));
        assertFalse(md.add("a", 2)); // duplicate pair no-op
        clock.drain();
        assertEquals(2, keyCountRuns.get());
        assertEquals(2, totalCountRuns.get());
        assertEquals(2, keyARuns.get());
        assertEquals(1, pairA1Runs.get());
        assertEquals(2, pairA2Runs.get());

        // Adding second value under existing key "a" keeps keyCount at 1, but keyCount()
        // subscribes to the whole multi-dictionary, so its reader reruns
        assertTrue(md.add("a", 1));
        clock.drain();
        assertEquals(3, keyCountRuns.get());
        assertEquals(3, totalCountRuns.get());
        assertEquals(3, keyARuns.get());
        assertEquals(2, pairA1Runs.get());
        assertEquals(List.of(1, 2), md.getValues("a")); // sorted by valueCompare

        var v1 = md.value();
        assertTrue(md.remove("a", 1));
        assertTrue(md.remove("a", 2));
        // Empty group removed automatically
        assertFalse(md.containsKey("a"));
        assertEquals(0, md.keyCount());

        md.addAll(List.of(new KeyValue<>("b", 10), new KeyValue<>("b", 20)));
        var v2 = md.value();
        var diff = v2.diff(v1);
        assertEquals(4, diff.size());
        assertTrue(diff.stream().anyMatch(d -> d.kind() == ChangeKind.REMOVED && "a".equals(d.key()) && d.value() == 1));
        assertTrue(diff.stream().anyMatch(d -> d.kind() == ChangeKind.ADDED && "b".equals(d.key()) && d.value() == 20));

        assertTrue(md.removeKey("b"));
        assertTrue(md.isEmpty());
        s.shutdown();
        clock.drain();
    }
}
