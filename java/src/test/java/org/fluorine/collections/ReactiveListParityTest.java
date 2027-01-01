package org.fluorine.collections;

import static org.junit.jupiter.api.Assertions.*;

import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.concurrent.atomic.AtomicReference;
import org.fluorine.FakeClock;
import org.fluorine.Reaction;
import org.fluorine.Reactive;
import org.fluorine.ReactiveException;
import org.fluorine.Reactor;
import org.fluorine.Register;
import org.fluorine.Scheduler;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;

/** Case-by-case port of {@code js/test/reactiveList.test.js}. */
class ReactiveListParityTest {

    record Id(int id, int n, String tag) {
        Id(int id) { this(id, 0, ""); }
    }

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

    private static List<String> copy(ReactiveList<String> list) {
        List<String> out = new ArrayList<>();
        for (String s : list) out.add(s);
        return out;
    }

    private static String readIndex(ReactiveList<String> list, int index) {
        try {
            return list.get(index);
        } catch (IndexOutOfBoundsException e) {
            return "missing";
        }
    }

    @Test
    void startsEmptyOrFromAnIterableAndDoesNotNeedAScheduler() {
        ReactiveList<String> empty = new ReactiveList<>();
        ReactiveList<String> fromArray = new ReactiveList<>(List.of());
        assertEquals(0, empty.size());
        assertEquals(0, fromArray.size());
        assertInstanceOf(Register.class, empty);
        assertInstanceOf(ReactiveList.ListVersion.class, empty.value());
        ReactiveList<String> list = new ReactiveList<>(List.of("a", "b", "c"));
        assertEquals(3, list.size());
        assertEquals("a", list.get(0));
        assertEquals("c", list.get(2));
        assertEquals(3, list.value().size());
        assertEquals("b", list.value().get(1));
        assertSame(list.value(), list.value());
    }

    @Test
    void copiesAnIterableAndKeepsLaterEditsOfTheSourceOffTheList() {
        List<String> source = new ArrayList<>(List.of("a", "b"));
        ReactiveList<String> list = new ReactiveList<>(source);
        source.add("c");
        source.set(0, "z");
        assertEquals(List.of("a", "b"), copy(list));
        assertEquals(List.of(1, 2), new ReactiveList<>(List.of(1, 2)).value().items());
    }

    @Test
    void rejectsNullInitialContents() {
        assertThrows(NullPointerException.class, () -> new ReactiveList<String>(null));
    }

    @Test
    void keepsANameAndComparesElementsWithACustomEquals() {
        Id first = new Id(1, 1, "");
        Id same = new Id(1, 2, "");
        Id other = new Id(2, 3, "");
        ReactiveList<Id> list = new ReactiveList<>(List.of(first), "lines", (a, b) -> a.id() == b.id());
        assertEquals("lines", list.name());
        assertFalse(list.set(0, same));
        assertSame(first, list.get(0));
        assertTrue(list.contains(new Id(1)));
        assertEquals(0, list.indexOf(new Id(1)));
        assertFalse(list.contains(other));
        assertFalse(list.remove(other));
        var before = list.value();
        assertTrue(list.set(0, other));
        assertSame(other, list.get(0));
        var diff = list.value().diff(before);
        assertEquals(1, diff.size());
        assertEquals(ChangeKind.UPDATED, diff.get(0).kind());
        assertEquals(0, diff.get(0).index());
        assertTrue(list.remove(new Id(2)));
        assertEquals(0, list.size());
    }

    @Test
    void doesNotSubscribeOrNotifyWhileItIsConstructed() {
        AtomicInteger runs = new AtomicInteger();
        AtomicReference<ReactiveList<Integer>> created = new AtomicReference<>();
        reactor.add(() -> {
            runs.incrementAndGet();
            created.set(new ReactiveList<>(List.of(1, 2)));
        });
        assertEquals(0, runs.get());
        clock.drain();
        assertEquals(1, runs.get());
        created.get().add(3);
        clock.drain();
        assertEquals(1, runs.get());
        assertEquals(List.of(1, 2, 3), created.get().value().items());
        assertEquals(0, errors.size());
    }

    @Test
    void insertsAtTheStartMiddleAndEnd() {
        ReactiveList<String> list = new ReactiveList<>(List.of("b", "d"));
        list.insert(0, "a");
        list.insert(2, "c");
        list.insert(list.size(), "e");
        list.add("f");
        assertEquals(List.of("a", "b", "c", "d", "e", "f"), copy(list));
    }

    @Test
    void rejectsAnInsertOutsideTheListAndLeavesTheList() {
        ReactiveList<String> list = new ReactiveList<>(List.of("a"));
        var picture = list.value();
        assertThrows(IndexOutOfBoundsException.class, () -> list.insert(-1, "z"));
        assertThrows(IndexOutOfBoundsException.class, () -> list.insert(2, "z"));
        assertSame(picture, list.value());
    }

    @Test
    void removesTheFirstMatchAndReportsAMiss() {
        ReactiveList<String> list = new ReactiveList<>(List.of("a", "b", "a"));
        assertFalse(list.remove("missing"));
        assertTrue(list.remove("a"));
        assertEquals(List.of("b", "a"), copy(list));
    }

    @Test
    void removesByIndexAndRejectsAnIndexOutsideTheList() {
        ReactiveList<String> list = new ReactiveList<>(List.of("a", "b", "c"));
        assertEquals("b", list.removeAt(1));
        assertEquals(List.of("a", "c"), copy(list));
        var picture = list.value();
        assertThrows(IndexOutOfBoundsException.class, () -> list.removeAt(2));
        assertThrows(IndexOutOfBoundsException.class, () -> list.removeAt(-1));
        assertSame(picture, list.value());
    }

    @Test
    void replacesAnElementKeepsAnEqualWriteAndRejectsABadIndex() {
        ReactiveList<String> list = new ReactiveList<>(List.of("a", "b"));
        assertFalse(list.set(0, "a"));
        assertTrue(list.set(1, "c"));
        assertEquals(List.of("a", "c"), copy(list));
        assertThrows(IndexOutOfBoundsException.class, () -> list.set(2, "z"));
    }

    @Test
    void treatsNaNAsEqualAndNegativeZeroAsDistinctFromZero() {
        ReactiveList<Double> list = new ReactiveList<>(List.of(Double.NaN, 0.0));
        assertTrue(list.contains(Double.NaN));
        assertEquals(0, list.indexOf(Double.longBitsToDouble(0x7ff8000000000001L)));
        assertFalse(list.set(0, Double.NaN));
        assertTrue(list.set(1, -0.0));
    }

    @Test
    void walksASnapshotSoAWriteDuringIterationDoesNotChangeTheWalk() {
        ReactiveList<String> list = new ReactiveList<>(List.of("a", "b", "c"));
        List<String> seen = new ArrayList<>();
        for (String item : list) {
            seen.add(item);
            if (item.equals("a")) list.removeAt(0);
        }
        assertEquals(List.of("a", "b", "c"), seen);
        assertEquals(List.of("b", "c"), copy(list));
    }

    @Test
    void rerunsCountAndValueReadersWhenThePictureChangesNotOnAnEqualWrite() {
        ReactiveList<Integer> list = new ReactiveList<>(List.of(10, 20));
        AtomicInteger idx0 = new AtomicInteger();
        AtomicInteger count = new AtomicInteger();
        AtomicInteger has30 = new AtomicInteger();
        reactor.add(() -> { idx0.incrementAndGet(); list.get(0); });
        reactor.add(() -> { count.incrementAndGet(); list.size(); });
        reactor.add(() -> { has30.incrementAndGet(); list.contains(30); });
        clock.drain();
        assertEquals(List.of(1, 1, 1), List.of(idx0.get(), count.get(), has30.get()));
        list.set(1, 25);
        clock.drain();
        assertEquals(List.of(1, 2, 1), List.of(idx0.get(), count.get(), has30.get()));
        list.add(30);
        clock.drain();
        assertEquals(List.of(1, 3, 2), List.of(idx0.get(), count.get(), has30.get()));
        list.add(30);
        clock.drain();
        assertEquals(List.of(1, 4, 2), List.of(idx0.get(), count.get(), has30.get()));
    }

    @Test
    void followsIndexesAcrossAnInsertAndLeavesEarlierPositionsAlone() {
        ReactiveList<String> list = new ReactiveList<>(List.of("a", "b", "c"));
        List<List<String>> seen = List.of(new ArrayList<>(), new ArrayList<>(), new ArrayList<>(), new ArrayList<>());
        for (int index = 0; index < 4; index++) {
            int i = index;
            reactor.add(() -> seen.get(i).add(readIndex(list, i)));
        }
        clock.drain();
        list.insert(1, "x");
        clock.drain();
        assertEquals(List.of("a"), seen.get(0));
        assertEquals(List.of("b", "x"), seen.get(1));
        assertEquals(List.of("c", "b"), seen.get(2));
        assertEquals(List.of("missing", "c"), seen.get(3));
    }

    @Test
    void followsIndexesAcrossARemovalIncludingAPositionThatBecomesAbsent() {
        ReactiveList<String> list = new ReactiveList<>(List.of("a", "b", "c"));
        List<List<String>> seen = List.of(new ArrayList<>(), new ArrayList<>(), new ArrayList<>());
        for (int index = 0; index < 3; index++) {
            int i = index;
            reactor.add(() -> seen.get(i).add(readIndex(list, i)));
        }
        clock.drain();
        list.removeAt(1);
        clock.drain();
        assertEquals(List.of("a"), seen.get(0));
        assertEquals(List.of("b", "c"), seen.get(1));
        assertEquals(List.of("c", "missing"), seen.get(2));
    }

    @Test
    void skipsAShiftedPositionWhoseValueIsStillEqual() {
        ReactiveList<String> list = new ReactiveList<>(List.of("a", "b", "b"));
        List<List<String>> seen = List.of(new ArrayList<>(), new ArrayList<>(), new ArrayList<>());
        for (int index = 0; index < 3; index++) {
            int i = index;
            reactor.add(() -> seen.get(i).add(readIndex(list, i)));
        }
        clock.drain();
        list.removeAt(1);
        clock.drain();
        assertEquals(List.of("b"), seen.get(1));
        assertEquals(List.of("b", "missing"), seen.get(2));
        list.insert(0, "a");
        clock.drain();
        assertEquals(List.of("a"), seen.get(0));
        assertEquals(List.of("b", "a"), seen.get(1));
        assertEquals(List.of("b", "missing", "b"), seen.get(2));
    }

    @Test
    void notifiesOnlyTheReplacedPositionAndPresenceOnlyWhenACountCrosses() {
        ReactiveList<String> list = new ReactiveList<>(List.of("a", "b", "a"));
        AtomicInteger idx1 = new AtomicInteger();
        AtomicInteger hasB = new AtomicInteger();
        AtomicInteger hasA = new AtomicInteger();
        reactor.add(() -> { idx1.incrementAndGet(); list.get(1); });
        reactor.add(() -> { hasB.incrementAndGet(); list.contains("b"); });
        reactor.add(() -> { hasA.incrementAndGet(); list.contains("a"); });
        clock.drain();
        list.set(1, "c");
        clock.drain();
        assertEquals(2, idx1.get());
        assertEquals(2, hasB.get());
        assertEquals(1, hasA.get());
    }

    @Test
    void runsAPastEndReadWhenALaterWriteMakesThatPositionPresent() {
        ReactiveList<String> list = new ReactiveList<>();
        AtomicInteger runs = new AtomicInteger();
        List<String> seen = new ArrayList<>();
        reactor.add(() -> {
            runs.incrementAndGet();
            try {
                seen.add(list.get(0));
            } catch (IndexOutOfBoundsException e) {
                seen.add("missing");
            }
        });
        clock.drain();
        assertEquals(1, runs.get());
        list.add("a");
        clock.drain();
        assertEquals(2, runs.get());
        assertEquals(List.of("missing", "a"), seen);
    }

    @Test
    void subscribesAPastEndReadThatTheReactionDoesNotCatch() {
        ReactiveList<String> list = new ReactiveList<>();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            list.get(0);
        });
        clock.drain();
        assertEquals(1, runs.get());
        assertEquals(1, errors.size());
        list.add("a");
        clock.drain();
        assertEquals(2, runs.get());
    }

    @Test
    void doesNotSubscribeANegativeIndex() {
        ReactiveList<String> list = new ReactiveList<>(List.of("a"));
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            try {
                list.get(-1);
            } catch (IndexOutOfBoundsException ignored) {
            }
        });
        clock.drain();
        list.add("b");
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void tracksPresenceAcrossCopiesReplacementAndClear() {
        ReactiveList<String> list = new ReactiveList<>(List.of("a", "a"));
        List<Boolean> present = new ArrayList<>();
        reactor.add(() -> present.add(list.contains("a")));
        clock.drain();
        list.remove("a");
        clock.drain();
        assertEquals(List.of(true), present);
        list.remove("a");
        clock.drain();
        assertEquals(List.of(true, false), present);
    }

    @Test
    void clearNotifiesTheWholeListOccupiedPositionsAndValuesThatWerePresent() {
        ReactiveList<String> list = new ReactiveList<>(List.of("a", "a", "b"));
        List<List<String>> seen = List.of(new ArrayList<>(), new ArrayList<>(), new ArrayList<>(), new ArrayList<>());
        int[] indexes = {0, 1, 2, 4};
        for (int k = 0; k < indexes.length; k++) {
            int index = indexes[k];
            int slot = k;
            reactor.add(() -> seen.get(slot).add(readIndex(list, index)));
        }
        List<Boolean> hasC = new ArrayList<>();
        reactor.add(() -> hasC.add(list.contains("c")));
        clock.drain();
        list.clear();
        clock.drain();
        assertEquals(List.of("a", "missing"), seen.get(0));
        assertEquals(List.of("b", "missing"), seen.get(2));
        assertEquals(List.of("missing"), seen.get(3));
        assertEquals(List.of(false), hasC);
        list.clear();
        clock.drain();
        assertEquals(List.of("a", "missing"), seen.get(0));
        list.add("z");
        clock.drain();
        assertEquals(List.of("a", "missing", "z"), seen.get(0));
    }

    @Test
    void doesNothingWhenClearIsCalledOnAnEmptyList() {
        ReactiveList<String> list = new ReactiveList<>();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> { runs.incrementAndGet(); list.size(); });
        clock.drain();
        list.clear();
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void readsTheWholeListFromIndexOfIncludingWhenThatIndexDoesNotMove() {
        ReactiveList<String> list = new ReactiveList<>(List.of("a", "b"));
        List<Integer> found = new ArrayList<>();
        List<Boolean> present = new ArrayList<>();
        reactor.add(() -> found.add(list.indexOf("a")));
        reactor.add(() -> present.add(list.contains("a")));
        clock.drain();
        list.set(1, "c");
        clock.drain();
        assertEquals(List.of(0, 0), found);
        assertEquals(List.of(true), present);
        list.remove("a");
        clock.drain();
        assertEquals(List.of(0, 0, -1), found);
        assertEquals(List.of(true, false), present);
    }

    @Test
    void enumerationSubscribesToTheWholeListEvenWhenTheWalkIsEmptyOrStopsEarly() {
        ReactiveList<String> list = new ReactiveList<>();
        List<List<String>> seen = new ArrayList<>();
        reactor.add(() -> {
            List<String> c = new ArrayList<>();
            for (String item : list) c.add(item);
            seen.add(c);
        });
        clock.drain();
        list.add("a");
        clock.drain();
        assertEquals(List.of(List.of(), List.of("a")), seen);

        ReactiveList<String> filled = new ReactiveList<>(List.of("a", "a"));
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            for (String item : filled) {
                if (item.equals("a")) break;
            }
        });
        clock.drain();
        filled.insert(0, "a");
        clock.drain();
        assertEquals(2, runs.get());
    }

    @Test
    void doesNotSubscribeWhenCodeReadsAPicture() {
        ReactiveList<String> list = new ReactiveList<>(List.of("a", "b"));
        var picture = list.value();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            picture.size();
            picture.get(0);
            picture.contains("b");
        });
        clock.drain();
        list.add("c");
        clock.drain();
        assertEquals(1, runs.get());
        assertEquals(List.of("a", "b"), picture.items());
    }

    @Test
    void coalescesSeveralWritesIntoOneScheduledRunAndDoesNotRunThemInline() {
        ReactiveList<String> list = new ReactiveList<>();
        List<List<String>> seen = new ArrayList<>();
        reactor.add(() -> seen.add(new ArrayList<>(list.value().items())));
        clock.drain();
        list.add("a");
        list.insert(0, "b");
        list.set(1, "c");
        list.remove("b");
        assertEquals(List.of(List.of()), seen);
        clock.drain();
        assertEquals(List.of(List.of(), List.of("c")), seen);
    }

    @Test
    void aReactionThatWritesWithoutReadingIsNotScheduledAgain() {
        ReactiveList<Integer> list = new ReactiveList<>();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            if (runs.incrementAndGet() == 1) {
                list.add(1);
                list.clear();
            }
        });
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void seesTheFinalPictureWhenARunWritesSeveralTimes() {
        ReactiveList<String> list = new ReactiveList<>();
        List<List<String>> seen = new ArrayList<>();
        reactor.add(() -> seen.add(new ArrayList<>(list.value().items())));
        clock.drain();
        list.add("a");
        list.add("b");
        clock.drain();
        assertEquals(List.of(List.of(), List.of("a", "b")), seen);
    }

    @Test
    void doesNotSubscribeAReadMadeWhileRecordingIsPaused() {
        ReactiveList<String> list = new ReactiveList<>();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            Reaction.pause(() -> {
                list.size();
                list.value();
                list.contains("a");
                readIndex(list, 0);
            });
        });
        clock.drain();
        list.add("a");
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void doesNotRunADisposedReactionIncludingOneAlreadyQueued() {
        ReactiveList<String> list = new ReactiveList<>();
        AtomicInteger runs = new AtomicInteger();
        var reaction = reactor.add(() -> { runs.incrementAndGet(); list.size(); });
        clock.drain();
        list.add("a");
        reaction.dispose();
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void doesNotRunReactionsAfterTheReactorIsDisposed() {
        ReactiveList<String> list = new ReactiveList<>();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> { runs.incrementAndGet(); list.size(); });
        clock.drain();
        reactor.dispose();
        list.add("a");
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void keepsAnOldPictureIntactAfterLaterWrites() {
        ReactiveList<String> list = new ReactiveList<>(List.of("a", "b"));
        var v1 = list.value();
        list.set(1, "B");
        list.add("c");
        assertEquals(List.of("a", "b"), v1.items());
        assertEquals(List.of("a", "B", "c"), list.value().items());
    }

    @Test
    void reusesThePictureWhenAWriteIsEqual() {
        ReactiveList<String> list = new ReactiveList<>(List.of("a"));
        var picture = list.value();
        assertFalse(list.set(0, "a"));
        assertSame(picture, list.value());
    }

    @Test
    void diffsUpdatedAddedAndRemovedEntriesInIndexOrder() {
        ReactiveList<String> list = new ReactiveList<>(List.of("a", "b", "c"));
        var before = list.value();
        list.set(1, "B");
        list.add("d");
        var changes = list.value().diff(before);
        assertEquals(ChangeKind.UPDATED, changes.get(0).kind());
        assertEquals(1, changes.get(0).index());
        assertEquals(ChangeKind.ADDED, changes.get(1).kind());
        assertEquals(3, changes.get(1).index());
        var removed = new ReactiveList<>(List.of("a")).value().diff(before);
        assertEquals(ChangeKind.REMOVED, removed.get(0).kind());
        assertEquals(ChangeKind.REMOVED, removed.get(1).kind());
    }

    @Test
    void showsAMiddleInsertAsUpdatesAtTheShiftedIndexesAndAnAddAtTheTail() {
        ReactiveList<String> list = new ReactiveList<>(List.of("a", "c"));
        var before = list.value();
        list.insert(1, "b");
        var changes = list.value().diff(before);
        assertEquals(2, changes.size());
        assertEquals(ChangeKind.UPDATED, changes.get(0).kind());
        assertEquals(1, changes.get(0).index());
        assertEquals("b", changes.get(0).newValue());
        assertEquals(ChangeKind.ADDED, changes.get(1).kind());
        assertEquals(2, changes.get(1).index());
    }

    @Test
    void treatsANullPreviousAsEmpty() {
        ReactiveList<String> list = new ReactiveList<>(Arrays.asList((String) null));
        var before = list.value();
        assertEquals(1, before.diff(null).size());
        assertEquals(ChangeKind.ADDED, before.diff(null).get(0).kind());
    }

    @Test
    void removesOnlyTheFirstOfSeveralEqualElements() {
        Id first = new Id(1, 0, "first");
        Id second = new Id(1, 0, "second");
        Id other = new Id(2, 0, "other");
        ReactiveList<Id> list = new ReactiveList<>(List.of(other, first, second), (a, b) -> a.id() == b.id());
        List<Boolean> present = new ArrayList<>();
        reactor.add(() -> present.add(list.contains(new Id(1))));
        clock.drain();
        assertEquals(1, list.indexOf(new Id(1, 0, "query")));
        assertTrue(list.remove(new Id(1, 0, "query")));
        clock.drain();
        assertSame(other, list.get(0));
        assertSame(second, list.get(1));
        assertEquals(List.of(true), present);
        assertTrue(list.remove(new Id(1)));
        clock.drain();
        assertEquals(List.of(true, false), present);
    }

    @Test
    void rejectsNegativeIndexesWithoutPublishing() {
        ReactiveList<String> list = new ReactiveList<>(List.of("a", "b"));
        var picture = list.value();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> { runs.incrementAndGet(); list.size(); });
        clock.drain();
        for (int index : new int[] {-1, -2}) {
            assertThrows(IndexOutOfBoundsException.class, () -> list.get(index));
            assertThrows(IndexOutOfBoundsException.class, () -> list.set(index, "z"));
            assertThrows(IndexOutOfBoundsException.class, () -> list.insert(index, "z"));
            assertThrows(IndexOutOfBoundsException.class, () -> list.removeAt(index));
        }
        assertThrows(IndexOutOfBoundsException.class, () -> list.insert(3, "z"));
        assertThrows(IndexOutOfBoundsException.class, () -> list.set(2, "z"));
        assertThrows(IndexOutOfBoundsException.class, () -> list.removeAt(2));
        clock.drain();
        assertEquals(1, runs.get());
        assertSame(picture, list.value());
    }

    @Test
    void refusesWholeListAssignment() {
        ReactiveList<String> list = new ReactiveList<>(List.of("a"));
        var picture = list.value();
        assertThrows(ReactiveException.class, () -> list.setValue(picture));
        assertThrows(ReactiveException.class, () -> list.exchange(picture));
        assertSame(picture, list.value());
        assertEquals(List.of("a"), copy(list));
    }

    @Test
    void letsAThrowingEqualsReachTheWriterAndStoreNothing() {
        AtomicInteger checks = new AtomicInteger();
        ReactiveList<String> list = new ReactiveList<>(List.of("a"), (a, b) -> {
            checks.incrementAndGet();
            throw new RuntimeException("bad equals");
        });
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> { runs.incrementAndGet(); list.size(); });
        clock.drain();
        RuntimeException error = assertThrows(RuntimeException.class, () -> list.set(0, "b"));
        assertEquals("bad equals", error.getMessage());
        assertEquals(1, checks.get());
        assertEquals(List.of("a"), list.value().items());
        clock.drain();
        assertEquals(1, runs.get());
        assertEquals(0, errors.size());
    }
}
