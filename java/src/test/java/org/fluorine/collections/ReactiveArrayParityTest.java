package org.fluorine.collections;

import static org.junit.jupiter.api.Assertions.*;

import java.util.ArrayList;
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

/** Case-by-case port of {@code js/test/reactiveArray.test.js}. */
class ReactiveArrayParityTest {

    record Slot(int id, int n) {}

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

    private static <T> List<T> copy(Iterable<T> items) {
        List<T> out = new ArrayList<>();
        for (T item : items) out.add(item);
        return out;
    }

    @Test
    void startsFromALengthOrAnIterableAndDoesNotNeedAScheduler() {
        ReactiveArray<Integer> filled = new ReactiveArray<>(3, 5);
        assertEquals(List.of(5, 5, 5), copy(filled));
        ReactiveArray<String> arr = new ReactiveArray<>(List.of("a", "b"));
        assertEquals(2, arr.length());
        assertEquals("a", arr.get(0));
        assertInstanceOf(Register.class, arr);
        assertInstanceOf(ReactiveArray.ArrayVersion.class, arr.value());
        assertSame(arr.value(), arr.value());
    }

    @Test
    void copiesAnIterableAndKeepsLaterEditsOfTheSourceOffTheArray() {
        List<Integer> src = new ArrayList<>(List.of(1, 2));
        ReactiveArray<Integer> arr = new ReactiveArray<>(src);
        src.set(0, 9);
        assertEquals(List.of(1, 2), copy(arr));
    }

    @Test
    void rejectsABadLengthAndNullSource() {
        assertThrows(IllegalArgumentException.class, () -> new ReactiveArray<Integer>(-1));
        assertThrows(NullPointerException.class, () -> new ReactiveArray<Integer>((List<Integer>) null));
    }

    @Test
    void keepsANameAndComparesSlotsWithACustomEquals() {
        Slot first = new Slot(1, 1);
        Slot same = new Slot(1, 2);
        ReactiveArray<Slot> arr = new ReactiveArray<>(List.of(first), "slots", (a, b) -> a.id() == b.id());
        assertEquals("slots", arr.name());
        assertFalse(arr.set(0, same));
        assertSame(first, arr.get(0));
    }

    @Test
    void doesNotSubscribeOrNotifyWhileItIsConstructed() {
        AtomicInteger runs = new AtomicInteger();
        AtomicReference<ReactiveArray<Integer>> created = new AtomicReference<>();
        reactor.add(() -> {
            runs.incrementAndGet();
            created.set(new ReactiveArray<>(List.of(1, 2)));
        });
        clock.drain();
        assertEquals(1, runs.get());
        created.get().set(0, 9);
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void replacesOneSlotAndLeavesTheOthersWhereTheyAre() {
        ReactiveArray<Integer> arr = new ReactiveArray<>(3, 0);
        List<Integer> seen0 = new ArrayList<>();
        reactor.add(() -> seen0.add(arr.get(0)));
        clock.drain();
        arr.set(1, 42);
        clock.drain();
        assertEquals(List.of(0), seen0);
        arr.set(0, 7);
        clock.drain();
        assertEquals(List.of(0, 7), seen0);
    }

    @Test
    void keepsAnEqualWriteAndTheStoredInstance() {
        List<Integer> kept = new ArrayList<>(List.of(1));
        ReactiveArray<List<Integer>> arr = new ReactiveArray<>(List.of(kept));
        var picture = arr.value();
        assertFalse(arr.set(0, kept));
        assertSame(picture, arr.value());
        assertSame(kept, arr.get(0));
    }

    @Test
    void treatsNaNAsEqualAndNegativeZeroAsDistinctFromZero() {
        ReactiveArray<Double> arr = new ReactiveArray<>(List.of(Double.NaN, 0.0));
        assertFalse(arr.set(0, Double.NaN));
        assertTrue(arr.set(1, -0.0));
    }

    @Test
    void rejectsAnIndexOutsideTheArrayAndPublishesNothing() {
        ReactiveArray<Integer> arr = new ReactiveArray<>(List.of(1));
        var picture = arr.value();
        assertThrows(IndexOutOfBoundsException.class, () -> arr.set(1, 0));
        assertThrows(IndexOutOfBoundsException.class, () -> arr.get(3));
        assertThrows(IndexOutOfBoundsException.class, () -> arr.get(-1));
        assertSame(picture, arr.value());
    }

    @Test
    void walksASnapshotSoAWriteDuringIterationDoesNotChangeTheWalk() {
        ReactiveArray<String> arr = new ReactiveArray<>(List.of("a", "b", "c"));
        List<String> seen = new ArrayList<>();
        for (String item : arr) {
            seen.add(item);
            if (item.equals("a")) arr.set(0, "z");
        }
        assertEquals(List.of("a", "b", "c"), seen);
        assertEquals(List.of("z", "b", "c"), copy(arr));
    }

    @Test
    void refusesWholeArrayAssignment() {
        ReactiveArray<String> arr = new ReactiveArray<>(List.of("a"));
        var picture = arr.value();
        assertThrows(ReactiveException.class, () -> arr.setValue(picture));
        assertThrows(ReactiveException.class, () -> arr.exchange(picture));
        assertSame(picture, arr.value());
    }

    @Test
    void letsAThrowingEqualsReachTheWriterAndStoreNothing() {
        ReactiveArray<String> broken = new ReactiveArray<>(List.of("a"), null, (a, b) -> {
            throw new RuntimeException("bad equals");
        });
        RuntimeException error = assertThrows(RuntimeException.class, () -> broken.set(0, "b"));
        assertEquals("bad equals", error.getMessage());
        assertEquals(List.of("a"), broken.value().items());
    }

    @Test
    void rerunsWholeArrayReadersWhenASlotChangesNotOnAnEqualWrite() {
        ReactiveArray<Integer> arr = new ReactiveArray<>(List.of(1, 2));
        List<List<Integer>> whole = new ArrayList<>();
        reactor.add(() -> whole.add(copy(arr)));
        clock.drain();
        arr.set(0, 1);
        clock.drain();
        assertEquals(1, whole.size());
        arr.set(0, 5);
        clock.drain();
        assertEquals(List.of(List.of(1, 2), List.of(5, 2)), whole);
    }

    @Test
    void notifiesOnlyTheSlotThatChanged() {
        ReactiveArray<Integer> arr = new ReactiveArray<>(List.of(1, 2));
        List<Integer> slot1 = new ArrayList<>();
        reactor.add(() -> slot1.add(arr.get(1)));
        clock.drain();
        arr.set(0, 5);
        clock.drain();
        assertEquals(List.of(2), slot1);
        arr.set(1, 6);
        clock.drain();
        assertEquals(List.of(2, 6), slot1);
    }

    @Test
    void treatsNegativeZeroIndexAsSlotZeroAndDoesNotSubscribeAnIndexThatCanNeverExist() {
        ReactiveArray<String> arr = new ReactiveArray<>(List.of("a", "b"));
        List<String> zero = new ArrayList<>();
        AtomicInteger outside = new AtomicInteger();
        reactor.add(() -> zero.add(arr.get(-0)));
        reactor.add(() -> {
            outside.incrementAndGet();
            try {
                arr.get(5);
            } catch (IndexOutOfBoundsException ignored) {
            }
        });
        clock.drain();
        arr.set(1, "y");
        clock.drain();
        assertEquals(List.of("a"), zero);
        assertEquals(1, outside.get());
    }

    @Test
    void reportsAnUncaughtOutOfRangeReadAndDoesNotSubscribeIt() {
        ReactiveArray<Integer> arr = new ReactiveArray<>(List.of(1));
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            arr.get(4);
        });
        clock.drain();
        assertEquals(1, runs.get());
        assertEquals(1, errors.size());
        arr.set(0, 2);
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void enumerationSubscribesToTheWholeArrayEvenWhenTheWalkStopsEarly() {
        ReactiveArray<Integer> arr = new ReactiveArray<>(List.of(1, 2));
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            for (Integer ignored : arr) break;
        });
        clock.drain();
        arr.set(1, 3);
        clock.drain();
        assertEquals(2, runs.get());
    }

    @Test
    void doesNotSubscribeWhenCodeReadsAPicture() {
        ReactiveArray<Integer> arr = new ReactiveArray<>(List.of(1, 2));
        var picture = arr.value();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            picture.get(0);
            picture.length();
        });
        clock.drain();
        arr.set(0, 9);
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void coalescesSeveralWritesIntoOneScheduledRunAndDoesNotRunThemInline() {
        ReactiveArray<Integer> arr = new ReactiveArray<>(List.of(0, 0));
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            copy(arr);
        });
        clock.drain();
        arr.set(0, 1);
        arr.set(1, 2);
        assertEquals(1, runs.get());
        clock.drain();
        assertEquals(2, runs.get());
    }

    @Test
    void aReactionThatWritesWithoutReadingIsNotScheduledAgain() {
        ReactiveArray<Integer> arr = new ReactiveArray<>(List.of(0));
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            if (runs.incrementAndGet() == 1) arr.set(0, 1);
        });
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void seesTheFinalPictureWhenARunWritesSeveralTimes() {
        ReactiveArray<Integer> arr = new ReactiveArray<>(List.of(0));
        List<Integer> seen = new ArrayList<>();
        reactor.add(() -> seen.add(arr.get(0)));
        clock.drain();
        arr.set(0, 1);
        arr.set(0, 2);
        clock.drain();
        assertEquals(List.of(0, 2), seen);
    }

    @Test
    void doesNotSubscribeAReadMadeWhileRecordingIsPaused() {
        ReactiveArray<Integer> arr = new ReactiveArray<>(List.of(0));
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            Reaction.pause(() -> arr.get(0));
        });
        clock.drain();
        arr.set(0, 1);
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void doesNotRunADisposedReactionIncludingOneAlreadyQueued() {
        ReactiveArray<Integer> arr = new ReactiveArray<>(List.of(0));
        AtomicInteger runs = new AtomicInteger();
        var reaction = reactor.add(() -> {
            runs.incrementAndGet();
            arr.get(0);
        });
        clock.drain();
        arr.set(0, 1);
        reaction.dispose();
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void doesNotRunReactionsAfterTheReactorIsDisposed() {
        ReactiveArray<Integer> arr = new ReactiveArray<>(List.of(0));
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            arr.get(0);
        });
        clock.drain();
        reactor.dispose();
        arr.set(0, 1);
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void keepsAnOldPictureIntactAfterLaterWrites() {
        ReactiveArray<Integer> arr = new ReactiveArray<>(List.of(1, 2));
        var before = arr.value();
        arr.set(0, 9);
        assertEquals(List.of(1, 2), before.items());
        assertEquals(List.of(9, 2), arr.value().items());
    }

    @Test
    void reusesThePictureWhenAWriteIsEqual() {
        ReactiveArray<Integer> arr = new ReactiveArray<>(List.of(1, 2));
        var picture = arr.value();
        arr.set(0, 1);
        assertSame(picture, arr.value());
    }

    @Test
    void diffsUpdatedSlotsInIndexOrder() {
        ReactiveArray<Integer> arr = new ReactiveArray<>(3, 0);
        var v1 = arr.value();
        arr.set(1, 42);
        arr.set(0, 7);
        var changes = arr.value().diff(v1);
        assertEquals(2, changes.size());
        assertEquals(0, changes.get(0).index());
        assertEquals(1, changes.get(1).index());
        assertEquals(ChangeKind.UPDATED, changes.get(0).kind());
    }

    @Test
    void treatsANullPreviousAsEmpty() {
        ReactiveArray<Integer> arr = new ReactiveArray<>(List.of(1, 2));
        assertEquals(2, arr.value().diff(null).size());
        assertEquals(ChangeKind.ADDED, arr.value().diff(null).get(0).kind());
    }
}
