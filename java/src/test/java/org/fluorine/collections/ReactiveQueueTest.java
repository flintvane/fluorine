package org.fluorine.collections;

import static org.junit.jupiter.api.Assertions.*;

import java.util.List;
import java.util.NoSuchElementException;
import java.util.Optional;
import java.util.concurrent.atomic.AtomicInteger;
import org.fluorine.FakeClock;
import org.fluorine.Reactor;
import org.fluorine.Scheduler;
import org.junit.jupiter.api.Test;

class ReactiveQueueTest {

    @Test
    void headCountPresenceFifoAndSnapshots() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        ReactiveQueue<String> q = new ReactiveQueue<>();
        assertTrue(q.isEmpty());
        assertThrows(NoSuchElementException.class, q::peek);
        assertThrows(NoSuchElementException.class, q::dequeue);
        assertEquals(Optional.empty(), q.tryPeek());
        assertEquals(Optional.empty(), q.tryDequeue());

        AtomicInteger headRuns = new AtomicInteger();
        AtomicInteger sizeRuns = new AtomicInteger();
        AtomicInteger hasB = new AtomicInteger();
        rx.add(() -> { q.tryPeek(); headRuns.incrementAndGet(); });
        rx.add(() -> { q.size(); sizeRuns.incrementAndGet(); });
        rx.add(() -> { q.contains("b"); hasB.incrementAndGet(); });
        clock.drain();

        q.enqueue("a"); // empty->non-empty wakes head & size, not hasB
        clock.drain();
        assertEquals(2, headRuns.get());
        assertEquals(2, sizeRuns.get());
        assertEquals(1, hasB.get());

        q.enqueue("b"); // head unchanged -> head does NOT rerun; size & hasB rerun
        clock.drain();
        assertEquals(2, headRuns.get());
        assertEquals(3, sizeRuns.get());
        assertEquals(2, hasB.get());

        var v1 = q.value();
        assertEquals("a", q.dequeue());
        clock.drain();
        assertEquals(3, headRuns.get());
        assertEquals("b", q.peek());

        var v2 = q.value();
        assertEquals(List.of("a", "b"), v1.items());
        assertEquals(List.of("b"), v2.items());
        assertFalse(v2.diff(v1).isEmpty());

        q.enqueueAll(List.of("c", "d"));
        assertEquals(3, q.size());
        q.clear();
        assertTrue(q.isEmpty());
        s.shutdown();
        clock.drain();
    }
}
