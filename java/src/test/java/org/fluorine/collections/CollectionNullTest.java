package org.fluorine.collections;

import static org.junit.jupiter.api.Assertions.*;

import java.util.ArrayList;
import java.util.Arrays;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.concurrent.atomic.AtomicInteger;
import org.fluorine.FakeClock;
import org.fluorine.ReactiveException;
import org.fluorine.Reactor;
import org.fluorine.Register;
import org.fluorine.Scheduler;
import org.fluorine.collections.CollectionChanges.ElementChange;
import org.fluorine.collections.CollectionChanges.EntryChange;
import org.fluorine.collections.CollectionChanges.KeyValue;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.function.Executable;

class CollectionNullTest {
    private FakeClock clock;
    private Scheduler scheduler;
    private Reactor reactor;

    @BeforeEach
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
        org.fluorine.Reactive.setUnhandledException(null);
    }

    private static List<String> withNull() {
        return Arrays.asList("b", null, "c");
    }

    /** Insertion-ordered map whose first entry is valid. */
    private static List<Map<String, String>> mapsWithNull() {
        var nullKey = new java.util.LinkedHashMap<String, String>();
        nullKey.put("b", "2");
        nullKey.put(null, "3");
        var nullValue = new java.util.LinkedHashMap<String, String>();
        nullValue.put("b", "2");
        nullValue.put("c", null);
        return List.of(nullKey, nullValue);
    }

    private static List<List<KeyValue<String, String>>> badPairs() {
        return List.of(
            List.of(new KeyValue<>("b", "2"), new KeyValue<>(null, "3")),
            List.of(new KeyValue<>("b", "2"), new KeyValue<>("c", null)),
            Arrays.asList(new KeyValue<>("b", "2"), null));
    }

    private static void rejects(Executable action) {
        NullPointerException e = assertThrows(NullPointerException.class, action);
        assertNotNull(e.getMessage());
        assertTrue(e.getMessage().contains("null"), e.getMessage());
    }

    @Test
    void constructorsRejectNullInitialElementsKeysAndValues() {
        rejects(() -> new ReactiveList<>(withNull()));
        rejects(() -> new ReactiveArray<>(withNull()));
        rejects(() -> new ReactiveArray<String>(2));
        rejects(() -> new ReactiveArray<String>(2, null));
        rejects(() -> new ReactiveArray<String>(0, null));
        rejects(() -> new ReactiveQueue<>(withNull()));
        rejects(() -> new ReactiveSet<>(withNull()));
        rejects(() -> new ReactiveSortedSet<>(withNull()));
        rejects(() -> new ReactiveHashedSet<>(withNull()));
        for (Map<String, String> m : mapsWithNull()) {
            rejects(() -> new ReactiveDictionary<>(m));
            rejects(() -> new ReactiveSortedDictionary<>(m));
            rejects(() -> new ReactiveHashedDictionary<>(m));
        }
        for (var pairs : badPairs()) {
            rejects(() -> new ReactiveMultiDictionary<>(pairs, null, null, null, null, null));
        }
        assertEquals(0, new ReactiveArray<String>(0).length());
    }

    @Test
    void singleWritesRejectNullWithoutChangingCollections() {
        var list = new ReactiveList<>(List.of("a"));
        var array = new ReactiveArray<>(List.of("a"));
        var queue = new ReactiveQueue<>(List.of("a"));
        var set = new ReactiveSet<>(List.of("a"));
        var sorted = new ReactiveSortedSet<>(List.of("a"));
        var hashed = new ReactiveHashedSet<>(List.of("a"));
        var dict = new ReactiveDictionary<>(Map.of("a", "1"));
        var sortedDict = new ReactiveSortedDictionary<>(Map.of("a", "1"));
        var hashedDict = new ReactiveHashedDictionary<>(Map.of("a", "1"));
        var multi = new ReactiveMultiDictionary<String, String>();
        multi.add("a", "1");
        List<Register<?>> all = List.of(list, array, queue, set, sorted, hashed, dict, sortedDict, hashedDict, multi);
        List<String> before = all.stream().map(c -> String.valueOf(c.getValue())).toList();

        rejects(() -> list.add(null));
        rejects(() -> list.insert(0, null));
        rejects(() -> list.set(0, null));
        rejects(() -> array.set(0, null));
        rejects(() -> array.fill(null));
        rejects(() -> queue.enqueue(null));
        rejects(() -> queue.pushFront(null));
        rejects(() -> queue.pushBack(null));
        rejects(() -> set.add(null));
        rejects(() -> sorted.add(null));
        rejects(() -> hashed.add(null));
        for (var e : List.of(Arrays.asList(null, "2"), Arrays.asList("a", null))) {
            String k = e.get(0), v = e.get(1);
            rejects(() -> dict.set(k, v));
            rejects(() -> dict.put(k, v));
            rejects(() -> sortedDict.set(k, v));
            rejects(() -> sortedDict.put(k, v));
            rejects(() -> hashedDict.set(k, v));
            rejects(() -> hashedDict.put(k, v));
            rejects(() -> multi.add(k, v));
        }
        for (Register<?> c : all) {
            @SuppressWarnings({"unchecked", "rawtypes"})
            Register raw = c;
            assertThrows(ReactiveException.class, () -> raw.setValue(null));
        }
        assertEquals(before, all.stream().map(c -> String.valueOf(c.getValue())).toList());
    }

    @Test
    void bulkWritesContainingNullLeaveCollectionsUnchangedAndNotifyNothing() {
        var list = new ReactiveList<>(List.of("a"));
        var queue = new ReactiveQueue<>(List.of("a"));
        var set = new ReactiveSet<>(List.of("a"));
        var sorted = new ReactiveSortedSet<>(List.of("a"));
        var hashed = new ReactiveHashedSet<>(List.of("a"));
        var dict = new ReactiveDictionary<>(Map.of("a", "1"));
        var sortedDict = new ReactiveSortedDictionary<>(Map.of("a", "1"));
        var hashedDict = new ReactiveHashedDictionary<>(Map.of("a", "1"));
        var multi = new ReactiveMultiDictionary<String, String>();
        multi.add("a", "1");
        List<Register<?>> all = List.of(list, queue, set, sorted, hashed, dict, sortedDict, hashedDict, multi);
        List<Object> before = new ArrayList<>();
        for (Register<?> c : all) before.add(c.getValue());

        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            for (Register<?> c : all) c.value();
            list.contains("b");
            queue.contains("b");
            set.contains("b");
            dict.containsKey("b");
            multi.contains("b", "2");
        });
        clock.drain();
        assertEquals(1, runs.get());

        rejects(() -> list.addAll(withNull()));
        rejects(() -> list.replaceAll(withNull()));
        rejects(() -> queue.enqueueAll(withNull()));
        rejects(() -> set.addAll(withNull()));
        rejects(() -> set.replaceAll(withNull()));
        rejects(() -> sorted.addAll(withNull()));
        rejects(() -> sorted.replaceAll(withNull()));
        rejects(() -> hashed.addAll(withNull()));
        rejects(() -> hashed.replaceAll(withNull()));
        for (Map<String, String> m : mapsWithNull()) {
            rejects(() -> dict.putAll(m));
            rejects(() -> dict.replaceAll(m));
            rejects(() -> sortedDict.putAll(m));
            rejects(() -> sortedDict.replaceAll(m));
            rejects(() -> hashedDict.putAll(m));
            rejects(() -> hashedDict.replaceAll(m));
        }
        for (var pairs : badPairs()) {
            rejects(() -> multi.addAll(pairs));
        }
        rejects(() -> set.apply(List.of(
            new ElementChange<>(ChangeKind.REMOVED, "a"),
            new ElementChange<>(ChangeKind.ADDED, null))));
        rejects(() -> dict.apply(List.of(
            new EntryChange<>(ChangeKind.REMOVED, "a", "1", null),
            new EntryChange<>(ChangeKind.ADDED, "b", null, null))));
        rejects(() -> dict.apply(List.of(
            new EntryChange<>(ChangeKind.ADDED, "b", null, "2"),
            new EntryChange<>(ChangeKind.UPDATED, "a", "1", null))));
        rejects(() -> dict.apply(List.of(
            new EntryChange<>(ChangeKind.REMOVED, null, "1", null))));
        clock.drain();

        for (int i = 0; i < all.size(); i++) {
            assertSame(before.get(i), all.get(i).getValue(), all.get(i).getClass().getSimpleName());
        }
        assertEquals(1, runs.get());

        list.add("b");
        clock.drain();
        assertEquals(2, runs.get());
    }

    @Test
    void nullLookupsAndRemovalsThrowWithoutRecordingDependencies() {
        var list = new ReactiveList<>(List.of("a"));
        var queue = new ReactiveQueue<>(List.of("a"));
        var set = new ReactiveSet<>(List.of("a"));
        var sorted = new ReactiveSortedSet<>(List.of("a"));
        var hashed = new ReactiveHashedSet<>(List.of("a"));
        var dict = new ReactiveDictionary<>(Map.of("a", "1"));
        var sortedDict = new ReactiveSortedDictionary<>(Map.of("a", "1"));
        var hashedDict = new ReactiveHashedDictionary<>(Map.of("a", "1"));
        var multi = new ReactiveMultiDictionary<String, String>();
        multi.add("a", "1");

        var listSnapshot = list.value();
        var setSnapshot = set.value();
        var sortedSnapshot = sorted.value();
        var hashedSnapshot = hashed.value();
        var dictSnapshot = dict.value();
        var sortedDictSnapshot = sortedDict.value();
        var hashedDictSnapshot = hashedDict.value();
        var multiSnapshot = multi.value();

        List<Executable> reads = List.of(
            () -> list.contains(null),
            () -> list.indexOf(null),
            () -> listSnapshot.contains(null),
            () -> queue.contains(null),
            () -> set.contains(null),
            () -> setSnapshot.contains(null),
            () -> sorted.contains(null),
            () -> sortedSnapshot.contains(null),
            () -> hashed.contains(null),
            () -> hashedSnapshot.contains(null),
            () -> dict.get(null),
            () -> dict.containsKey(null),
            () -> dict.tryGet(null),
            () -> dict.getOrDefault(null, "x"),
            () -> dictSnapshot.get(null),
            () -> dictSnapshot.containsKey(null),
            () -> dictSnapshot.tryGet(null),
            () -> sortedDict.get(null),
            () -> sortedDict.containsKey(null),
            () -> sortedDict.tryGet(null),
            () -> sortedDict.getOrDefault(null, "x"),
            () -> sortedDictSnapshot.get(null),
            () -> sortedDictSnapshot.containsKey(null),
            () -> sortedDictSnapshot.tryGet(null),
            () -> hashedDict.get(null),
            () -> hashedDict.containsKey(null),
            () -> hashedDict.tryGet(null),
            () -> hashedDict.getOrDefault(null, "x"),
            () -> hashedDictSnapshot.get(null),
            () -> hashedDictSnapshot.containsKey(null),
            () -> hashedDictSnapshot.tryGet(null),
            () -> multi.containsKey(null),
            () -> multi.contains(null, "1"),
            () -> multi.contains("a", null),
            () -> multi.getValues(null),
            () -> multi.valueCount(null),
            () -> multiSnapshot.containsKey(null),
            () -> multiSnapshot.contains(null, "1"),
            () -> multiSnapshot.contains("a", null),
            () -> multiSnapshot.getValues(null));

        AtomicInteger runs = new AtomicInteger();
        AtomicInteger rejected = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            for (Executable read : reads) {
                try {
                    read.execute();
                } catch (NullPointerException expected) {
                    rejected.incrementAndGet();
                } catch (Throwable other) {
                    throw new AssertionError(other);
                }
            }
        });
        clock.drain();
        assertEquals(reads.size(), rejected.get());

        rejects(() -> list.remove((String) null));
        rejects(() -> set.remove(null));
        rejects(() -> sorted.remove(null));
        rejects(() -> hashed.remove(null));
        rejects(() -> dict.remove(null));
        rejects(() -> sortedDict.remove(null));
        rejects(() -> hashedDict.remove(null));
        rejects(() -> multi.remove(null, "1"));
        rejects(() -> multi.remove("a", null));
        rejects(() -> multi.removeKey(null));

        list.add("b");
        queue.enqueue("b");
        set.add("b");
        sorted.add("b");
        hashed.add("b");
        dict.set("b", "2");
        sortedDict.set("b", "2");
        hashedDict.set("b", "2");
        multi.add("b", "2");
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void optionalLookupsReturnStoredValuesOrEmpty() {
        var dict = new ReactiveDictionary<>(Map.of("a", "1"));
        var sortedDict = new ReactiveSortedDictionary<>(Map.of("a", "1"));
        var hashedDict = new ReactiveHashedDictionary<>(Map.of("a", "1"));
        assertEquals(Optional.of("1"), dict.tryGet("a"));
        assertEquals(Optional.of("1"), dict.value().tryGet("a"));
        assertEquals(Optional.of("1"), sortedDict.tryGet("a"));
        assertEquals(Optional.of("1"), sortedDict.value().tryGet("a"));
        assertEquals(Optional.of("1"), hashedDict.tryGet("a"));
        assertEquals(Optional.of("1"), hashedDict.value().tryGet("a"));
        assertTrue(dict.tryGet("missing").isEmpty());
        assertTrue(sortedDict.tryGet("missing").isEmpty());
        assertTrue(hashedDict.tryGet("missing").isEmpty());

        var q = new ReactiveQueue<>(List.of("a", "b", "c"));
        assertEquals(Optional.of("a"), q.tryPeek());
        assertEquals(Optional.of("a"), q.value().tryPeek());
        assertEquals(Optional.of("a"), q.tryPopFront());
        assertEquals(Optional.of("c"), q.tryPopBack());
        assertEquals(Optional.of("b"), q.tryDequeue());
        assertTrue(q.tryPeek().isEmpty());
        assertTrue(q.tryPopFront().isEmpty());
        assertTrue(q.tryPopBack().isEmpty());
        assertTrue(q.tryDequeue().isEmpty());

        Register<String> plain = new Register<>(null);
        assertNull(plain.value());
        plain.setValue("x");
        assertTrue(plain.setValue(null));
        assertNull(plain.value());
    }
}
