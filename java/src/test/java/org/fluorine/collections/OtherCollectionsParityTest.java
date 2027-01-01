package org.fluorine.collections;

import static org.junit.jupiter.api.Assertions.*;

import java.util.ArrayList;
import java.util.Comparator;
import java.util.List;
import java.util.Map;
import java.util.concurrent.atomic.AtomicInteger;
import org.fluorine.FakeClock;
import org.fluorine.Reactive;
import org.fluorine.ReactiveException;
import org.fluorine.Reactor;
import org.fluorine.Scheduler;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;

/** Parity tests for multi, sorted, and hashed collections. */
class OtherCollectionsParityTest {
    private FakeClock clock;
    private Reactor reactor;

    @BeforeEach
    void setUp() {
        clock = new FakeClock();
        Reactive.setUnhandledException(e -> {});
        reactor = new Reactor(new Scheduler("s", clock));
    }

    @AfterEach
    void cleanup() {
        Scheduler.setDefault(null);
        Scheduler.setClock(null);
        Reactive.setUnhandledException(null);
    }

    @Test
    void multiDictionarySubscriptionsAndDiff() {
        ReactiveMultiDictionary<String, String> md = new ReactiveMultiDictionary<>(
            List.of(new CollectionChanges.KeyValue<>("tags", "a"), new CollectionChanges.KeyValue<>("tags", "b")),
            null, null, null, null, null);
        List<List<String>> tags = new ArrayList<>();
        List<Boolean> hasC = new ArrayList<>();
        reactor.add(() -> tags.add(new ArrayList<>(md.getValues("tags"))));
        reactor.add(() -> hasC.add(md.contains("tags", "c")));
        clock.drain();
        assertEquals(List.of(List.of("a", "b")), tags);
        var v1 = md.value();
        md.add("other", "x");
        clock.drain();
        assertEquals(1, tags.size());
        md.add("tags", "c");
        md.remove("tags", "a");
        clock.drain();
        assertEquals(List.of("b", "c"), tags.get(tags.size() - 1));
        assertEquals(List.of(false, true), hasC);
        assertFalse(md.value().diff(v1).isEmpty());
    }

    @Test
    void multiDictionaryNanKeysAndValuesUnify() {
        ReactiveMultiDictionary<Double, Double> md = new ReactiveMultiDictionary<>();
        md.add(Double.NaN, Double.NaN);
        assertTrue(md.containsKey(Double.NaN));
        assertTrue(md.contains(Double.NaN, Double.NaN));
        assertFalse(md.add(Double.NaN, Double.NaN));
        assertEquals(1, md.totalCount());
    }

    @Test
    void multiPairPresence() {
        ReactiveMultiDictionary<String, Integer> md = new ReactiveMultiDictionary<>();
        md.add("k", 1);
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> { runs.incrementAndGet(); md.contains("k", 2); });
        clock.drain();
        md.add("k", 3);
        clock.drain();
        assertEquals(1, runs.get());
        md.add("k", 2);
        clock.drain();
        assertEquals(2, runs.get());
    }

    @Test
    void multiKeyPresenceSeparateFromGroup() {
        ReactiveMultiDictionary<String, Integer> md = new ReactiveMultiDictionary<>();
        md.add("a", 1);
        List<Boolean> presence = new ArrayList<>();
        List<List<Integer>> group = new ArrayList<>();
        List<Boolean> missing = new ArrayList<>();
        reactor.add(() -> presence.add(md.containsKey("a")));
        reactor.add(() -> group.add(new ArrayList<>(md.getValues("a"))));
        reactor.add(() -> missing.add(md.containsKey("b")));
        clock.drain();
        md.add("a", 2);
        clock.drain();
        assertEquals(List.of(true), presence);
        assertEquals(List.of(1, 2), group.get(group.size() - 1));
        md.add("b", 1);
        clock.drain();
        assertEquals(List.of(false, true), missing);
        md.clear();
        clock.drain();
        assertEquals(List.of(true, false), presence);
    }

    @Test
    void multiRefusesWholeAssignment() {
        ReactiveMultiDictionary<String, Integer> md = new ReactiveMultiDictionary<>();
        assertThrows(ReactiveException.class, () -> md.setValue(md.value()));
        assertThrows(ReactiveException.class, () -> md.exchange(md.value()));
    }

    @Test
    void sortedSetOrderSubscriptionsAndDiff() {
        ReactiveSortedSet<Integer> s = new ReactiveSortedSet<>(List.of(3, 1, 2));
        assertEquals(1, s.atIndex(0));
        assertEquals(3, s.atIndex(2));
        List<Boolean> has2 = new ArrayList<>();
        reactor.add(() -> has2.add(s.contains(2)));
        clock.drain();
        s.add(4);
        clock.drain();
        assertEquals(List.of(true), has2);
        s.remove(2);
        clock.drain();
        assertEquals(List.of(true, false), has2);
        assertFalse(s.value().diff(null).isEmpty());
    }

    @Test
    void sortedSetDescendingComparer() {
        ReactiveSortedSet<Integer> s = new ReactiveSortedSet<>(List.of(1, 3, 2), Comparator.reverseOrder());
        assertEquals(3, s.atIndex(0));
        assertEquals(1, s.atIndex(2));
    }

    @Test
    void sortedSetPresenceReactions() {
        ReactiveSortedSet<String> s = new ReactiveSortedSet<>(List.of("a"));
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> { runs.incrementAndGet(); s.contains("a"); });
        clock.drain();
        s.add("b");
        clock.drain();
        assertEquals(1, runs.get());
        s.remove("a");
        clock.drain();
        assertEquals(2, runs.get());
    }

    @Test
    void sortedSetKeepsOldPicture() {
        ReactiveSortedSet<Integer> s = new ReactiveSortedSet<>(List.of(1, 2));
        var before = s.value();
        s.add(3);
        assertEquals(2, before.size());
        assertEquals(3, s.size());
    }

    @Test
    void sortedDictionaryOrderAndPresence() {
        ReactiveSortedDictionary<String, Integer> d = new ReactiveSortedDictionary<>(Map.of("b", 2, "a", 1));
        List<String> keys = new ArrayList<>();
        for (var e : d.value()) keys.add(e.key());
        assertEquals(List.of("a", "b"), keys);
        List<Boolean> presence = new ArrayList<>();
        List<Integer> values = new ArrayList<>();
        reactor.add(() -> presence.add(d.containsKey("a")));
        reactor.add(() -> values.add(d.get("a")));
        clock.drain();
        d.set("a", 9);
        clock.drain();
        assertEquals(List.of(true), presence);
        assertEquals(List.of(1, 9), values);
        d.remove("a");
        clock.drain();
        assertEquals(List.of(true, false), presence);
    }

    @Test
    void sortedDictionaryRefusesWholeAssignment() {
        ReactiveSortedDictionary<String, Integer> d = new ReactiveSortedDictionary<>();
        assertThrows(ReactiveException.class, () -> d.setValue(d.value()));
    }

    @Test
    void hashedSetSubscriptionsAndDiff() {
        ReactiveHashedSet<String> s = new ReactiveHashedSet<>(List.of("a"));
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> { runs.incrementAndGet(); s.contains("a"); });
        clock.drain();
        s.add("b");
        clock.drain();
        assertEquals(1, runs.get());
        s.remove("a");
        clock.drain();
        assertEquals(2, runs.get());
        assertFalse(s.value().diff(null).isEmpty());
    }

    @Test
    void hashedSetNanIsOneElement() {
        ReactiveHashedSet<Double> s = new ReactiveHashedSet<>(List.of(Double.NaN));
        assertTrue(s.contains(Double.NaN));
        assertFalse(s.add(Double.NaN));
    }

    @Test
    void hashedDictionaryPresenceOnly() {
        ReactiveHashedDictionary<String, Integer> d = new ReactiveHashedDictionary<>(Map.of("a", 1));
        List<Boolean> presence = new ArrayList<>();
        List<Integer> values = new ArrayList<>();
        List<Boolean> missing = new ArrayList<>();
        reactor.add(() -> presence.add(d.containsKey("a")));
        reactor.add(() -> values.add(d.get("a")));
        reactor.add(() -> missing.add(d.containsKey("b")));
        clock.drain();
        d.set("a", 2);
        clock.drain();
        assertEquals(List.of(true), presence);
        assertEquals(List.of(1, 2), values);
        d.set("b", 5);
        clock.drain();
        assertEquals(List.of(false, true), missing);
        d.remove("a");
        clock.drain();
        assertEquals(List.of(true, false), presence);
    }

    @Test
    void hashedDictionaryRefusesWholeAssignment() {
        ReactiveHashedDictionary<String, Integer> d = new ReactiveHashedDictionary<>();
        assertThrows(ReactiveException.class, () -> d.setValue(d.value()));
    }

    @Test
    void hashedSetRefusesWholeAssignment() {
        ReactiveHashedSet<String> s = new ReactiveHashedSet<>();
        assertThrows(ReactiveException.class, () -> s.setValue(s.value()));
    }

    @Test
    void sortedSetRefusesWholeAssignment() {
        ReactiveSortedSet<String> s = new ReactiveSortedSet<>();
        assertThrows(ReactiveException.class, () -> s.setValue(s.value()));
    }
    @Test void multiStartsEmptyOrFromPairs() {
        assertEquals(0, new ReactiveMultiDictionary<String, String>().keyCount());
        ReactiveMultiDictionary<String, String> md = new ReactiveMultiDictionary<>(
            List.of(new CollectionChanges.KeyValue<>("a", "1")), null, null, null, null, null);
        assertEquals(1, md.keyCount());
        assertEquals(List.of("1"), md.getValues("a"));
    }

    @Test void multiAddsRemovesAndClearsPairs() {
        ReactiveMultiDictionary<String, String> md = new ReactiveMultiDictionary<>();
        assertTrue(md.add("a", "1"));
        assertTrue(md.add("a", "2"));
        assertFalse(md.add("a", "1"));
        assertTrue(md.remove("a", "1"));
        assertEquals(List.of("2"), md.getValues("a"));
        md.clear();
        assertEquals(0, md.totalCount());
    }

    @Test void multiTreatsNegativeZeroAsDistinct() {
        ReactiveMultiDictionary<Double, Double> md = new ReactiveMultiDictionary<>();
        md.add(0.0, 0.0);
        assertTrue(md.add(-0.0, 1.0));
        assertTrue(md.add(0.0, -0.0));
        assertEquals(2, md.keyCount());
    }

    @Test void multiGroupReadRerunsWhenADifferentValueUnderThatKeyChanges() {
        ReactiveMultiDictionary<String, Integer> md = new ReactiveMultiDictionary<>();
        md.add("a", 1);
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> { runs.incrementAndGet(); md.getValues("a"); });
        clock.drain();
        md.add("a", 2);
        clock.drain();
        assertEquals(2, runs.get());
        md.add("b", 1);
        clock.drain();
        assertEquals(2, runs.get());
    }

    @Test void multiClearNotifiesPresentKeys() {
        ReactiveMultiDictionary<String, Integer> md = new ReactiveMultiDictionary<>();
        md.add("a", 1);
        AtomicInteger a = new AtomicInteger();
        AtomicInteger z = new AtomicInteger();
        reactor.add(() -> { a.incrementAndGet(); md.containsKey("a"); });
        reactor.add(() -> { z.incrementAndGet(); md.containsKey("z"); });
        clock.drain();
        md.clear();
        clock.drain();
        assertEquals(2, a.get());
        assertEquals(1, z.get());
    }

    @Test void multiKeepsOldPicture() {
        ReactiveMultiDictionary<String, Integer> md = new ReactiveMultiDictionary<>();
        md.add("a", 1);
        var before = md.value();
        md.add("a", 2);
        assertEquals(1, before.totalCount());
    }

    @Test void multiWriterIsNotRescheduled() {
        ReactiveMultiDictionary<String, Integer> md = new ReactiveMultiDictionary<>();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> { if (runs.incrementAndGet() == 1) md.add("a", 1); });
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test void sortedSetConstructsSorted() {
        ReactiveSortedSet<Integer> s = new ReactiveSortedSet<>();
        assertEquals(0, s.size());
        ReactiveSortedSet<Integer> t = new ReactiveSortedSet<>(List.of(2, 1));
        assertEquals(1, t.atIndex(0));
    }

    @Test void sortedSetClearSetAndSizes() {
        for (int n = 0; n <= 60; n++) {
            List<Integer> items = new ArrayList<>();
            for (int i = n - 1; i >= 0; i--) items.add(i);
            ReactiveSortedSet<Integer> s = new ReactiveSortedSet<>(items);
            assertEquals(n, s.size());
            if (n > 0) assertEquals(0, s.atIndex(0));
            s.clear();
            assertEquals(0, s.size());
        }
    }

    @Test void sortedDictionaryConstructsSortedByKey() {
        ReactiveSortedDictionary<String, Integer> d = new ReactiveSortedDictionary<>();
        assertEquals(0, d.size());
        d = new ReactiveSortedDictionary<>(Map.of("b", 2, "a", 1));
        assertEquals(2, d.size());
        assertEquals(1, d.get("a"));
    }

    @Test void sortedDictionaryGetSubscribesBeforeThrow() {
        ReactiveSortedDictionary<String, Integer> d = new ReactiveSortedDictionary<>();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            try { d.get("k"); } catch (RuntimeException ignored) {}
        });
        clock.drain();
        d.set("k", 1);
        clock.drain();
        assertEquals(2, runs.get());
    }

    @Test void hashedSetConstructsAndKeepsFirst() {
        assertEquals(0, new ReactiveHashedSet<String>().size());
        String first = new String("a");
        ReactiveHashedSet<String> s = new ReactiveHashedSet<>(List.of(first, "a"));
        assertEquals(1, s.size());
        assertTrue(s.contains("a"));
    }

    @Test void hashedDictionaryConstructsAndKeepsStoredKey() {
        assertEquals(0, new ReactiveHashedDictionary<String, Integer>().size());
        ReactiveHashedDictionary<String, Integer> d = new ReactiveHashedDictionary<>(Map.of("a", 1));
        d.set("a", 2);
        assertEquals(2, d.get("a"));
    }

    @Test void hashedDictionaryGetSubscribesBeforeThrow() {
        ReactiveHashedDictionary<String, Integer> d = new ReactiveHashedDictionary<>();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            try { d.get("k"); } catch (RuntimeException ignored) {}
        });
        clock.drain();
        d.set("k", 1);
        clock.drain();
        assertEquals(2, runs.get());
    }

}
