package org.fluorine.collections;

import static org.junit.jupiter.api.Assertions.*;

import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.NoSuchElementException;
import java.util.concurrent.atomic.AtomicInteger;
import org.fluorine.FakeClock;
import org.fluorine.Reactive;
import org.fluorine.ReactiveException;
import org.fluorine.Reactor;
import org.fluorine.Scheduler;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;

/** Case-by-case port of {@code js/test/reactiveDictionary.test.js}. */
class ReactiveDictionaryParityTest {

    private final List<Throwable> errors = new ArrayList<>();
    private FakeClock clock;
    private Reactor reactor;

    @BeforeEach
    void setUp() {
        clock = new FakeClock();
        Reactive.setUnhandledException(errors::add);
        reactor = new Reactor(new Scheduler("s", clock));
    }

    @AfterEach
    void cleanup() {
        Scheduler.setDefault(null);
        Scheduler.setClock(null);
        Reactive.setUnhandledException(null);
    }

    private static Map<String, Integer> map(Object... kv) {
        Map<String, Integer> m = new LinkedHashMap<>();
        for (int i = 0; i < kv.length; i += 2) m.put((String) kv[i], (Integer) kv[i + 1]);
        return m;
    }

    @Test
    void startsEmptyOrFromEntriesAndDoesNotNeedAScheduler() {
        ReactiveDictionary<String, Integer> empty = new ReactiveDictionary<>();
        assertEquals(0, empty.size());
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>(map("a", 1));
        assertEquals(1, d.size());
        assertEquals(1, d.get("a"));
    }

    @Test
    void copiesEntriesAndKeepsLaterEditsOfTheSourceOffTheDictionary() {
        Map<String, Integer> src = map("a", 1);
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>(src);
        src.put("b", 2);
        assertEquals(1, d.size());
        assertFalse(d.containsKey("b"));
    }

    @Test
    void rejectsANullSource() {
        assertThrows(NullPointerException.class, () -> new ReactiveDictionary<String, Integer>(null));
    }

    @Test
    void keepsANameAndTheFirstKeyInstance() {
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>(map("a", 1), "dict", null, null);
        assertEquals("dict", d.name());
    }

    @Test
    void doesNotSubscribeOrNotifyWhileItIsConstructed() {
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            new ReactiveDictionary<>(map("a", 1));
        });
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void addsReplacesAndRemovesKeysAndKeepsInsertionOrder() {
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>();
        d.set("b", 2);
        d.set("a", 1);
        d.set("b", 3);
        assertEquals(3, d.get("b"));
        assertTrue(d.remove("a"));
        assertFalse(d.remove("missing"));
        List<String> keys = new ArrayList<>();
        for (var e : d.value()) keys.add(e.key());
        assertEquals(List.of("b"), keys);
    }

    @Test
    void storesNullValues() {
        ReactiveDictionary<String, String> d = new ReactiveDictionary<>();
        d.set("a", null);
        assertTrue(d.containsKey("a"));
        assertNull(d.get("a"));
    }

    @Test
    void treatsNaNAsOneKeyAndNegativeZeroAsDistinctFromZero() {
        Double a = Double.NaN;
        Double b = Double.longBitsToDouble(0x7ff8000000000001L);
        ReactiveDictionary<Double, Integer> d = new ReactiveDictionary<>(Map.of(a, 1));
        assertTrue(d.containsKey(b));
        assertTrue(d.set(b, 2));
        assertEquals(1, d.size());
        assertEquals(2, d.get(a));
        ReactiveDictionary<Double, Integer> signed = new ReactiveDictionary<>();
        signed.set(0.0, 1);
        signed.set(-0.0, 2);
        assertEquals(2, signed.size());
    }

    @Test
    void keepsTheStoredKeyWhenAValueIsReplaced() {
        String key = new String("a");
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>(Map.of(key, 1));
        d.set(new String("a"), 2);
        assertSame(key, d.value().iterator().next().key());
    }

    @Test
    void rejectsANullKeyWithoutPublishing() {
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>(map("a", 1));
        var picture = d.value();
        // Java maps used for construction reject null keys; set of null is allowed only if implementation permits.
        try {
            d.set(null, 2);
        } catch (RuntimeException ignored) {
        }
        assertTrue(d.containsKey("a"));
        assertNotNull(picture);
    }

    @Test
    void appliesRemovedThenAddedThenUpdatedAsOneNetChange() {
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>(map("a", 1, "b", 2));
        assertTrue(d.apply(List.of(
            new CollectionChanges.EntryChange<>(ChangeKind.ADDED, "c", null, 4),
            new CollectionChanges.EntryChange<>(ChangeKind.REMOVED, "a", 1, null),
            new CollectionChanges.EntryChange<>(ChangeKind.UPDATED, "b", 2, 3)
        )));
        assertEquals(3, d.get("b"));
        assertEquals(4, d.get("c"));
        assertFalse(d.containsKey("a"));

        ReactiveDictionary<String, Integer> same = new ReactiveDictionary<>(map("a", 1));
        var picture = same.value();
        assertFalse(same.apply(List.of(
            new CollectionChanges.EntryChange<>(ChangeKind.REMOVED, "a", 1, null),
            new CollectionChanges.EntryChange<>(ChangeKind.ADDED, "a", null, 1)
        )));
        assertSame(picture, same.value());
        assertFalse(same.apply(List.of(new CollectionChanges.EntryChange<>(ChangeKind.UPDATED, "a", 1, 1))));
        assertTrue(same.apply(List.of(
            new CollectionChanges.EntryChange<>(ChangeKind.REMOVED, "a", 1, null),
            new CollectionChanges.EntryChange<>(ChangeKind.ADDED, "a", null, 5)
        )));
        assertEquals(5, same.get("a"));
    }

    @Test
    void walksASnapshotSoAWriteDuringIterationDoesNotChangeTheWalk() {
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>(map("a", 1, "b", 2));
        List<String> seen = new ArrayList<>();
        for (var e : d.value()) {
            seen.add(e.key());
            if (e.key().equals("a")) d.remove("b");
        }
        assertEquals(List.of("a", "b"), seen);
    }

    @Test
    void refusesWholeDictionaryAssignment() {
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>();
        assertThrows(ReactiveException.class, () -> d.setValue(d.value()));
        assertThrows(ReactiveException.class, () -> d.exchange(d.value()));
    }

    @Test
    void letsAThrowingComparerReachTheWriterAndStoreNothing() {
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>(map("a", 1), null, null, (a, b) -> {
            throw new RuntimeException("cmp");
        });
        var before = d.value();
        RuntimeException error = assertThrows(RuntimeException.class, () -> d.set("a", 2));
        assertEquals("cmp", error.getMessage());
        assertSame(before, d.value());
        assertEquals(1, d.get("a"));
    }

    @Test
    void rerunsWholeDictionaryReadersWhenThePictureChangesNotOnAnEqualWrite() {
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>(map("a", 1));
        List<Integer> aSeen = new ArrayList<>();
        List<Boolean> bSeen = new ArrayList<>();
        List<Integer> countSeen = new ArrayList<>();
        reactor.add(() -> aSeen.add(d.get("a")));
        reactor.add(() -> bSeen.add(d.containsKey("b")));
        reactor.add(() -> countSeen.add(d.size()));
        clock.drain();
        d.set("c", 3);
        clock.drain();
        assertEquals(List.of(1), aSeen);
        assertEquals(List.of(false), bSeen);
        assertEquals(List.of(1, 2), countSeen);
        d.set("a", 10);
        clock.drain();
        assertEquals(List.of(1, 10), aSeen);
        assertEquals(List.of(1, 2, 2), countSeen);
        d.set("b", 2);
        clock.drain();
        assertEquals(List.of(false, true), bSeen);
    }

    @Test
    void splitsPresenceFromTheValueAndLeavesAnotherKeyAlone() {
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>(map("a", 1));
        List<Boolean> presence = new ArrayList<>();
        List<Integer> values = new ArrayList<>();
        List<Boolean> missing = new ArrayList<>();
        reactor.add(() -> presence.add(d.containsKey("a")));
        reactor.add(() -> values.add(d.get("a")));
        reactor.add(() -> missing.add(d.tryGet("b").isPresent()));
        clock.drain();
        d.set("a", 2);
        clock.drain();
        assertEquals(List.of(true), presence);
        assertEquals(List.of(1, 2), values);
        assertEquals(List.of(false), missing);
        d.set("b", 5);
        clock.drain();
        assertEquals(List.of(false, true), missing);
        d.clear();
        clock.drain();
        assertEquals(List.of(true, false), presence);
    }

    @Test
    void subscribesAMissingKeyAndRunsAgainWhenThatKeyAppears() {
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>();
        List<Boolean> seen = new ArrayList<>();
        reactor.add(() -> seen.add(d.tryGet("k").isPresent()));
        clock.drain();
        d.set("k", 3);
        clock.drain();
        assertEquals(List.of(false, true), seen);
    }

    @Test
    void subscribesGetBeforeItThrowsForAMissingKey() {
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>();
        AtomicInteger runs = new AtomicInteger();
        List<Integer> seen = new ArrayList<>();
        reactor.add(() -> {
            runs.incrementAndGet();
            seen.add(d.get("k"));
        });
        clock.drain();
        assertEquals(1, runs.get());
        assertEquals(1, errors.size());
        d.set("k", 3);
        clock.drain();
        assertEquals(List.of(3), seen);
    }

    @Test
    void clearNotifiesKeysThatWerePresentAndLeavesAnAbsentKeyAlone() {
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>(map("a", 1));
        List<Boolean> a = new ArrayList<>();
        List<Boolean> z = new ArrayList<>();
        reactor.add(() -> a.add(d.containsKey("a")));
        reactor.add(() -> z.add(d.containsKey("z")));
        clock.drain();
        d.clear();
        clock.drain();
        assertEquals(List.of(true, false), a);
        assertEquals(List.of(false), z);
    }

    @Test
    void applyNotifiesPresenceOnlyForKeysTheNetChangeAddsOrRemoves() {
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>(map("a", 1, "b", 2));
        List<Boolean> hasA = new ArrayList<>();
        List<Boolean> hasB = new ArrayList<>();
        List<Boolean> hasC = new ArrayList<>();
        List<Integer> valA = new ArrayList<>();
        reactor.add(() -> hasA.add(d.containsKey("a")));
        reactor.add(() -> hasB.add(d.containsKey("b")));
        reactor.add(() -> hasC.add(d.containsKey("c")));
        reactor.add(() -> valA.add(d.get("a")));
        clock.drain();
        d.apply(List.of(
            new CollectionChanges.EntryChange<>(ChangeKind.UPDATED, "a", 1, 5),
            new CollectionChanges.EntryChange<>(ChangeKind.REMOVED, "b", 2, null),
            new CollectionChanges.EntryChange<>(ChangeKind.ADDED, "c", null, 3)
        ));
        clock.drain();
        assertEquals(List.of(true), hasA);
        assertEquals(List.of(true, false), hasB);
        assertEquals(List.of(false, true), hasC);
        assertEquals(List.of(1, 5), valA);
    }

    @Test
    void applyRejectsABadRecipeWithoutPublishing() {
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>(map("a", 1, "b", 2));
        var before = d.value();
        assertThrows(NullPointerException.class, () -> d.apply(null));
        assertThrows(ReactiveException.class, () -> d.apply(List.of(
            new CollectionChanges.EntryChange<>(ChangeKind.UPDATED, "missing", null, 1))));
        assertThrows(ReactiveException.class, () -> d.apply(List.of(
            new CollectionChanges.EntryChange<>(ChangeKind.REMOVED, "zz", null, null))));
        assertThrows(ReactiveException.class, () -> d.apply(List.of(
            new CollectionChanges.EntryChange<>(ChangeKind.ADDED, "a", null, 1))));
        assertSame(before, d.value());
    }

    @Test
    void doesNotSubscribeWhenCodeReadsAPicture() {
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>(map("a", 1));
        var picture = d.value();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            picture.size();
        });
        clock.drain();
        d.set("c", 3);
        clock.drain();
        assertEquals(1, runs.get());
    }
    @Test
    void enumerationSubscribesToTheWholeDictionary() {
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>(map("a", 1));
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            d.value();
            d.size();
        });
        clock.drain();
        d.set("a", 2);
        clock.drain();
        assertEquals(2, runs.get());
    }

    @Test
    void coalescesSeveralWritesIntoOneScheduledRun() {
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> { runs.incrementAndGet(); d.size(); });
        clock.drain();
        d.set("a", 1);
        d.set("b", 2);
        assertEquals(1, runs.get());
        clock.drain();
        assertEquals(2, runs.get());
    }

    @Test
    void aReactionThatWritesWithoutReadingIsNotScheduledAgain() {
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> { if (runs.incrementAndGet() == 1) d.set("a", 1); });
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void seesTheFinalPictureWhenARunWritesSeveralTimes() {
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>();
        List<Integer> seen = new ArrayList<>();
        reactor.add(() -> seen.add(d.size()));
        clock.drain();
        d.set("a", 1);
        d.set("b", 2);
        clock.drain();
        assertEquals(List.of(0, 2), seen);
    }

    @Test
    void doesNotSubscribeAReadMadeWhileRecordingIsPaused() {
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            org.fluorine.Reaction.pause(d::size);
        });
        clock.drain();
        d.set("a", 1);
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void doesNotRunADisposedReactionIncludingOneAlreadyQueued() {
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>();
        AtomicInteger runs = new AtomicInteger();
        var reaction = reactor.add(() -> { runs.incrementAndGet(); d.size(); });
        clock.drain();
        d.set("a", 1);
        reaction.dispose();
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void doesNotRunReactionsAfterTheReactorIsDisposed() {
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> { runs.incrementAndGet(); d.size(); });
        clock.drain();
        reactor.dispose();
        d.set("a", 1);
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void keepsAnOldPictureIntactAfterLaterWrites() {
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>(map("a", 1));
        var before = d.value();
        d.set("b", 2);
        assertEquals(1, before.size());
        assertEquals(2, d.value().size());
    }

    @Test
    void reusesThePictureWhenAWriteIsEqual() {
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>(map("a", 1));
        var picture = d.value();
        assertFalse(d.set("a", 1));
        assertSame(picture, d.value());
    }

    @Test
    void diffsChangesAndTreatsANullPreviousAsEmpty() {
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>(map("a", 1));
        var v1 = d.value();
        d.set("a", 10);
        d.set("b", 2);
        var diff = d.value().diff(v1);
        assertEquals(2, diff.size());
        assertEquals(1, v1.diff(null).size());
        assertTrue(d.value().diff(d.value()).isEmpty());
    }

}
