package org.fluorine.collections;

import static org.junit.jupiter.api.Assertions.*;

import java.util.List;
import java.util.concurrent.atomic.AtomicInteger;
import org.fluorine.FakeClock;
import org.fluorine.Reactor;
import org.fluorine.Scheduler;
import org.junit.jupiter.api.Test;

class ReactiveListTest {

    @Test
    void indexSubscriptionsFineGrainedAndOutOfBoundsBehavior() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        ReactiveList<String> list = new ReactiveList<>(List.of("a", "b"));

        AtomicInteger idx0Runs = new AtomicInteger();
        AtomicInteger idx1Runs = new AtomicInteger();
        AtomicInteger idx2Runs = new AtomicInteger();
        AtomicInteger negRuns = new AtomicInteger();

        rx.add(() -> { list.get(0); idx0Runs.incrementAndGet(); });
        rx.add(() -> { list.get(1); idx1Runs.incrementAndGet(); });
        // Past-the-end index records subscription then throws
        rx.add(() -> {
            idx2Runs.incrementAndGet();
            try { list.get(2); } catch (IndexOutOfBoundsException ignored) {}
        });
        // Negative index throws without recording
        rx.add(() -> {
            negRuns.incrementAndGet();
            try { list.get(-1); } catch (IndexOutOfBoundsException ignored) {}
        });
        clock.drain();
        assertEquals(1, idx0Runs.get());
        assertEquals(1, idx1Runs.get());
        assertEquals(1, idx2Runs.get());
        assertEquals(1, negRuns.get());

        // Modifying index 1 only wakes idx1
        assertTrue(list.set(1, "B"));
        assertFalse(list.set(1, "B")); // identical write no-op
        clock.drain();
        assertEquals(1, idx0Runs.get());
        assertEquals(2, idx1Runs.get());
        assertEquals(1, idx2Runs.get());
        assertEquals(1, negRuns.get());

        // Appending index 2 wakes idx2, not idx0/idx1/neg
        list.add("c");
        clock.drain();
        assertEquals(1, idx0Runs.get());
        assertEquals(2, idx1Runs.get());
        assertEquals(2, idx2Runs.get());
        assertEquals(1, negRuns.get());
        assertEquals("c", list.get(2));
        s.shutdown();
        clock.drain();
    }

    @Test
    void presenceCountInsertRemoveClearReplaceAllAndDiff() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        ReactiveList<String> list = new ReactiveList<>(List.of("x", "x"));

        AtomicInteger hasX = new AtomicInteger();
        AtomicInteger sizeRuns = new AtomicInteger();
        rx.add(() -> { list.contains("x"); hasX.incrementAndGet(); });
        rx.add(() -> { list.size(); sizeRuns.incrementAndGet(); });
        clock.drain();
        assertEquals(1, hasX.get());
        assertEquals(1, sizeRuns.get());

        // Removing one of two "x" keeps presence true -> hasX does NOT rerun
        assertTrue(list.remove("x"));
        clock.drain();
        assertEquals(1, hasX.get());
        assertEquals(2, sizeRuns.get());

        // Removing last "x" flips presence 1->0 -> hasX reruns
        assertTrue(list.remove("x"));
        clock.drain();
        assertEquals(2, hasX.get());
        assertEquals(3, sizeRuns.get());

        var v1 = list.value();
        list.addAll(List.of("a", "b", "c"));
        list.insert(1, "a2");
        assertEquals("a2", list.removeAt(1));
        var v2 = list.value();
        assertEquals(0, v1.size());
        assertEquals(List.of("a", "b", "c"), v2.items());

        var diff = v2.diff(v1);
        assertEquals(3, diff.size());
        assertEquals(ChangeKind.ADDED, diff.get(0).kind());

        list.replaceAll(List.of("a", "B"));
        var v3 = list.value();
        var diff2 = v3.diff(v2);
        assertEquals(2, diff2.size());
        assertEquals(ChangeKind.UPDATED, diff2.get(0).kind());
        assertEquals(1, diff2.get(0).index());
        assertEquals(ChangeKind.REMOVED, diff2.get(1).kind());
        assertEquals(2, diff2.get(1).index());

        list.clear();
        assertTrue(list.isEmpty());
        s.shutdown();
        clock.drain();
    }

    @Test
    void customEqualityAndNullElements() {
        ReactiveList<String> list = new ReactiveList<>(List.of("Hi"), String::equalsIgnoreCase);
        assertFalse(list.set(0, "HI"));
        assertTrue(list.contains("hi"));
        list.add(null);
        assertTrue(list.contains(null));
        assertNull(list.get(1));
    }
}
