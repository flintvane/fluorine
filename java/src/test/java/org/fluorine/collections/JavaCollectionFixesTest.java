package org.fluorine.collections;

import static org.junit.jupiter.api.Assertions.*;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Random;
import java.util.Set;
import java.util.TreeMap;
import java.util.TreeSet;
import java.util.concurrent.ConcurrentLinkedQueue;
import java.util.concurrent.atomic.AtomicInteger;
import org.fluorine.FakeClock;
import org.fluorine.ReactiveException;
import org.fluorine.Reactor;
import org.fluorine.Scheduler;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.Test;

/** Tests for the collection fixes after the Documentation pass over the Java examples. */
class JavaCollectionFixesTest {

    private FakeClock clock;
    private Scheduler scheduler;
    private Reactor reactor;

    @org.junit.jupiter.api.BeforeEach
    void setUp() {
        clock = new FakeClock();
        scheduler = new Scheduler(clock);
        reactor = new Reactor(scheduler);
    }

    @AfterEach
    void cleanup() {
        scheduler.shutdown();
        clock.drain();
        Scheduler.setDefault(null);
        Scheduler.setClock(null);
        ReactiveReset();
    }

    private static void ReactiveReset() {
        org.fluorine.Reactive.setUnhandledException(null);
    }

    @Test
    void queuePopsAndPushFrontNotifyPresenceReaders() {
        ReactiveQueue<String> q = new ReactiveQueue<>(List.of("a", "b"));
        AtomicInteger hasA = new AtomicInteger();
        AtomicInteger hasB = new AtomicInteger();
        reactor.add(() -> { q.contains("a"); hasA.incrementAndGet(); });
        reactor.add(() -> { q.contains("b"); hasB.incrementAndGet(); });
        clock.drain();

        assertEquals("a", q.popFront());
        clock.drain();
        assertEquals(2, hasA.get());
        assertEquals(1, hasB.get());

        q.pushFront("a");
        clock.drain();
        assertEquals(3, hasA.get());

        assertEquals("b", q.popBack());
        clock.drain();
        assertEquals(2, hasB.get());

        q.pushBack("b");
        clock.drain();
        assertEquals(3, hasB.get());
        assertTrue(q.tryPopFront().isPresent()); // removes "a"
        clock.drain();
        assertEquals(4, hasA.get());
        assertTrue(q.tryPopBack().isPresent()); // removes "b"
        clock.drain();
        assertEquals(4, hasB.get());
    }

    @Test
    void queuePopKeepsPresenceWhenADuplicateRemains() {
        ReactiveQueue<String> q = new ReactiveQueue<>(List.of("a", "a"));
        AtomicInteger hasA = new AtomicInteger();
        reactor.add(() -> { q.contains("a"); hasA.incrementAndGet(); });
        clock.drain();
        q.popFront();
        clock.drain();
        assertEquals(1, hasA.get());
        q.popFront();
        clock.drain();
        assertEquals(2, hasA.get());
    }

    @Test
    void enqueueAllNotifiesTailReaders() {
        ReactiveQueue<String> q = new ReactiveQueue<>(List.of("a"));
        List<String> tails = new ArrayList<>();
        reactor.add(() -> tails.add(q.peekBack()));
        clock.drain();
        q.enqueueAll(List.of("b", "c"));
        clock.drain();
        assertEquals(List.of("a", "c"), tails);
    }

    @Test
    void tryPopsAreAtomicUnderContention() throws Exception {
        ReactiveQueue<Integer> q = new ReactiveQueue<>();
        int total = 20000;
        for (int i = 0; i < total; i++) q.pushBack(i);
        ConcurrentLinkedQueue<Throwable> errors = new ConcurrentLinkedQueue<>();
        AtomicInteger taken = new AtomicInteger();
        Runnable worker = () -> {
            try {
                while (true) {
                    Maybe<Integer> m = Thread.currentThread().getId() % 2 == 0 ? q.tryPopFront() : q.tryPopBack();
                    if (m.isEmpty()) return;
                    taken.incrementAndGet();
                }
            } catch (Throwable t) {
                errors.add(t);
            }
        };
        List<Thread> threads = new ArrayList<>();
        for (int i = 0; i < 4; i++) threads.add(new Thread(worker));
        threads.forEach(Thread::start);
        for (Thread t : threads) t.join();
        assertTrue(errors.isEmpty(), "errors: " + errors);
        assertEquals(total, taken.get());
        assertTrue(q.isEmpty());
    }

    @Test
    void storedNullIsDistinctFromMissing() {
        ReactiveQueue<String> q = new ReactiveQueue<>();
        q.pushBack(null);
        Maybe<String> peek = q.tryPeek();
        assertTrue(peek.isPresent());
        assertNull(peek.value());
        Maybe<String> popped = q.tryPopFront();
        assertTrue(popped.isPresent());
        assertNull(popped.value());
        assertTrue(q.tryPopFront().isEmpty());
        q.pushFront(null);
        Maybe<String> back = q.tryPopBack();
        assertTrue(back.isPresent());
        assertNull(back.value());
        assertTrue(q.value().tryPeek().isEmpty());

        ReactiveDictionary<String, String> d = new ReactiveDictionary<>();
        d.set("k", null);
        assertTrue(d.tryGet("k").isPresent());
        assertNull(d.tryGet("k").value());
        assertTrue(d.tryGet("missing").isEmpty());
        assertTrue(d.value().tryGet("k").isPresent());

        ReactiveSortedDictionary<String, String> sd = new ReactiveSortedDictionary<>();
        sd.set("k", null);
        assertTrue(sd.tryGet("k").isPresent());
        assertNull(sd.tryGet("k").value());
        assertTrue(sd.tryGet("missing").isEmpty());
        assertTrue(sd.value().tryGet("k").isPresent());

        ReactiveHashedDictionary<String, String> hd = new ReactiveHashedDictionary<>();
        hd.set("k", null);
        assertTrue(hd.tryGet("k").isPresent());
        assertNull(hd.tryGet("k").value());
        assertTrue(hd.tryGet("missing").isEmpty());
        assertTrue(hd.value().tryGet("k").isPresent());
    }

    @Test
    void diffRejectsAPictureFromAnotherCollectionExceptOnListsArraysAndQueues() {
        ReactiveSet<Integer> s1 = new ReactiveSet<>(List.of(1));
        ReactiveSet<Integer> s2 = new ReactiveSet<>(List.of(2));
        assertThrows(ReactiveException.class, () -> s1.value().diff(s2.value()));
        assertEquals(1, s1.value().diff(null).size());
        assertTrue(s1.value().diff(s1.value()).isEmpty());

        ReactiveDictionary<String, Integer> d1 = new ReactiveDictionary<>(Map.of("a", 1));
        ReactiveDictionary<String, Integer> d2 = new ReactiveDictionary<>(Map.of("a", 1));
        assertThrows(ReactiveException.class, () -> d1.value().diff(d2.value()));

        ReactiveMultiDictionary<String, Integer> m1 = new ReactiveMultiDictionary<>();
        ReactiveMultiDictionary<String, Integer> m2 = new ReactiveMultiDictionary<>();
        m1.add("a", 1);
        m2.add("a", 1);
        assertThrows(ReactiveException.class, () -> m1.value().diff(m2.value()));

        ReactiveSortedSet<Integer> ss1 = new ReactiveSortedSet<>(List.of(1));
        ReactiveSortedSet<Integer> ss2 = new ReactiveSortedSet<>(List.of(1));
        assertThrows(ReactiveException.class, () -> ss1.value().diff(ss2.value()));

        ReactiveSortedDictionary<String, Integer> sd1 = new ReactiveSortedDictionary<>(Map.of("a", 1));
        ReactiveSortedDictionary<String, Integer> sd2 = new ReactiveSortedDictionary<>(Map.of("a", 1));
        assertThrows(ReactiveException.class, () -> sd1.value().diff(sd2.value()));

        ReactiveHashedSet<Integer> hs1 = new ReactiveHashedSet<>(List.of(1));
        ReactiveHashedSet<Integer> hs2 = new ReactiveHashedSet<>(List.of(1));
        assertThrows(ReactiveException.class, () -> hs1.value().diff(hs2.value()));

        ReactiveHashedDictionary<String, Integer> hd1 = new ReactiveHashedDictionary<>(Map.of("a", 1));
        ReactiveHashedDictionary<String, Integer> hd2 = new ReactiveHashedDictionary<>(Map.of("a", 1));
        assertThrows(ReactiveException.class, () -> hd1.value().diff(hd2.value()));

        ReactiveList<Integer> l1 = new ReactiveList<>(List.of(1, 2));
        ReactiveList<Integer> l2 = new ReactiveList<>(List.of(1, 3));
        assertEquals(1, l1.value().diff(l2.value()).size());
        ReactiveArray<Integer> a1 = new ReactiveArray<>(List.of(1, 2));
        ReactiveArray<Integer> a2 = new ReactiveArray<>(List.of(1, 3));
        assertEquals(1, a1.value().diff(a2.value()).size());
    }

    @Test
    void versionsHaveReadableToString() {
        assertEquals("ListVersion[a, b]", new ReactiveList<>(List.of("a", "b")).value().toString());
        assertEquals("ArrayVersion[1, 2]", new ReactiveArray<>(List.of(1, 2)).value().toString());
        assertEquals("QueueVersion[q]", new ReactiveQueue<>(List.of("q")).value().toString());
        assertEquals("SetVersion[1]", new ReactiveSet<>(List.of(1)).value().toString());
        assertEquals("DictionaryVersion[KeyValue[key=a, value=1]]",
                new ReactiveDictionary<>(Map.of("a", 1)).value().toString());
        assertEquals("SortedSetVersion[1, 2]", new ReactiveSortedSet<>(List.of(2, 1)).value().toString());
        assertEquals("SortedDictionaryVersion[KeyValue[key=a, value=1]]",
                new ReactiveSortedDictionary<>(Map.of("a", 1)).value().toString());
        assertEquals("HashedSetVersion[1]", new ReactiveHashedSet<>(List.of(1)).value().toString());
        assertEquals("HashedDictionaryVersion[KeyValue[key=a, value=1]]",
                new ReactiveHashedDictionary<>(Map.of("a", 1)).value().toString());
        ReactiveMultiDictionary<String, Integer> md = new ReactiveMultiDictionary<>();
        md.add("a", 1);
        assertEquals("MultiDictionaryVersion[KeyValue[key=a, value=1]]", md.value().toString());
    }

    @Test
    void sortedAndHashedCollectionsMatchReferenceCollectionsAcrossRandomEdits() {
        Random rnd = new Random(42);
        ReactiveSortedSet<Integer> ss = new ReactiveSortedSet<>();
        TreeSet<Integer> rss = new TreeSet<>();
        ReactiveHashedSet<Integer> hs = new ReactiveHashedSet<>(List.of(), k -> k % 3, Integer::equals);
        Set<Integer> rhs = new HashSet<>();
        ReactiveSortedDictionary<Integer, Integer> sd = new ReactiveSortedDictionary<>();
        TreeMap<Integer, Integer> rsd = new TreeMap<>();
        ReactiveHashedDictionary<Integer, Integer> hd =
                new ReactiveHashedDictionary<>(Map.of(), k -> k % 3, Integer::equals, null);
        Map<Integer, Integer> rhd = new HashMap<>();
        for (int i = 0; i < 400; i++) {
            int k = rnd.nextInt(40);
            int v = rnd.nextInt(5);
            if (rnd.nextBoolean()) {
                ss.add(k); rss.add(k);
                hs.add(k); rhs.add(k);
                sd.set(k, v); rsd.put(k, v);
                hd.set(k, v); rhd.put(k, v);
            } else {
                ss.remove(k); rss.remove(k);
                hs.remove(k); rhs.remove(k);
                sd.remove(k); rsd.remove(k);
                hd.remove(k); rhd.remove(k);
            }
            assertEquals(new ArrayList<>(rss), ss.value().items());
            assertEquals(rhs.size(), hs.size());
            for (int j = 0; j < 40; j++) {
                assertEquals(rhs.contains(j), hs.contains(j));
                assertEquals(rsd.containsKey(j), sd.containsKey(j));
                assertEquals(rhd.containsKey(j), hd.containsKey(j));
                if (rsd.containsKey(j)) assertEquals(rsd.get(j), sd.get(j));
                if (rhd.containsKey(j)) assertEquals(rhd.get(j), hd.get(j));
            }
            assertEquals(rsd.size(), sd.size());
            assertEquals(rhd.size(), hd.size());
        }
    }
}
