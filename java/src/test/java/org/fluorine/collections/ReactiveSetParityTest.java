package org.fluorine.collections;

import static org.junit.jupiter.api.Assertions.*;

import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.atomic.AtomicInteger;
import org.fluorine.FakeClock;
import org.fluorine.Reaction;
import org.fluorine.Reactive;
import org.fluorine.ReactiveException;
import org.fluorine.Reactor;
import org.fluorine.Scheduler;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;

/** Case-by-case port of {@code js/test/reactiveSet.test.js}. */
class ReactiveSetParityTest {
    record Item(int id, String tag) {}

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

    @Test void startsEmptyOrFromAnIterable() {
        assertEquals(0, new ReactiveSet<String>().size());
        assertEquals(2, new ReactiveSet<>(List.of(1, 2)).size());
    }

    @Test void keepsTheFirstInstanceAndCopiesTheIterable() {
        String first = new String("a");
        List<String> src = new ArrayList<>(List.of(first, "a", "b"));
        ReactiveSet<String> s = new ReactiveSet<>(src, "letters", null);
        src.add("c");
        assertEquals("letters", s.name());
        assertEquals(2, s.size());
        assertSame(first, s.value().iterator().next());
    }

    @Test void rejectsNull() {
        assertThrows(NullPointerException.class, () -> new ReactiveSet<String>(null));
    }

    @Test void doesNotSubscribeWhileConstructed() {
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> { runs.incrementAndGet(); new ReactiveSet<>(List.of(1)); });
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test void addsRemovesAndClears() {
        ReactiveSet<String> s = new ReactiveSet<>();
        assertTrue(s.add("a"));
        assertFalse(s.add("a"));
        assertTrue(s.remove("a"));
        assertFalse(s.remove("a"));
        s.add("b");
        s.clear();
        assertEquals(0, s.size());
    }

    @Test void keepsTheStoredInstanceWhenAddedAgain() {
        Item first = new Item(1, "a");
        ReactiveSet<Item> s = new ReactiveSet<>(List.of(first), (a, b) -> a.id() == b.id());
        assertFalse(s.add(new Item(1, "b")));
        assertSame(first, s.value().iterator().next());
    }

    @Test void treatsNaNAsOneElementAndNegativeZeroAsDistinct() {
        ReactiveSet<Double> s = new ReactiveSet<>(List.of(Double.NaN));
        assertTrue(s.contains(Double.NaN));
        assertFalse(s.add(Double.NaN));
        assertEquals(1, s.size());
        ReactiveSet<Double> signed = new ReactiveSet<>();
        signed.add(0.0);
        assertTrue(signed.add(-0.0));
        assertEquals(2, signed.size());
    }

    @Test void storesNull() {
        ReactiveSet<String> s = new ReactiveSet<>();
        assertTrue(s.add(null));
        assertTrue(s.contains(null));
    }

    @Test void replacesTheWholeSetInOneWrite() {
        ReactiveSet<Integer> s = new ReactiveSet<>(List.of(1, 2));
        s.replaceAll(List.of(2, 3));
        assertTrue(s.contains(3));
        assertFalse(s.contains(1));
        var picture = s.value();
        s.replaceAll(List.of(3, 2));
        assertSame(picture, s.value());
    }

    @Test void runsRemovedThenAddedThenUpdated() {
        Item first = new Item(1, "a");
        ReactiveSet<Item> s = new ReactiveSet<>(List.of(first), (a, b) -> a.id() == b.id());
        Item replacement = new Item(1, "b");
        assertTrue(s.apply(List.of(new CollectionChanges.ElementChange<>(ChangeKind.UPDATED, replacement))));
        assertSame(replacement, s.value().iterator().next());
        ReactiveSet<Integer> n = new ReactiveSet<>(List.of(1, 2));
        assertTrue(n.apply(List.of(
            new CollectionChanges.ElementChange<>(ChangeKind.REMOVED, 2),
            new CollectionChanges.ElementChange<>(ChangeKind.ADDED, 4))));
        assertTrue(n.contains(4));
        var before = n.value();
        assertThrows(ReactiveException.class, () -> n.apply(List.of(new CollectionChanges.ElementChange<>(ChangeKind.ADDED, 4))));
        assertThrows(ReactiveException.class, () -> n.apply(List.of(new CollectionChanges.ElementChange<>(ChangeKind.REMOVED, 9))));
        assertSame(before, n.value());
    }

    @Test void refusesWholeSetAssignment() {
        ReactiveSet<Integer> s = new ReactiveSet<>();
        assertThrows(ReactiveException.class, () -> s.setValue(s.value()));
        assertThrows(ReactiveException.class, () -> s.exchange(s.value()));
    }

    @Test void letsAThrowingEqualsReachTheWriter() {
        ReactiveSet<String> s = new ReactiveSet<>(List.of("a"), (a, b) -> { throw new RuntimeException("bad equals"); });
        assertThrows(RuntimeException.class, () -> s.add("b"));
        assertEquals(1, s.size());
    }

    @Test void rerunsWholeSetReadersWhenThePictureChanges() {
        ReactiveSet<Integer> s = new ReactiveSet<>(List.of(1, 2));
        List<Boolean> has3 = new ArrayList<>();
        List<Integer> counts = new ArrayList<>();
        reactor.add(() -> has3.add(s.contains(3)));
        reactor.add(() -> counts.add(s.size()));
        clock.drain();
        s.add(4);
        s.add(4);
        clock.drain();
        assertEquals(List.of(false), has3);
        assertEquals(List.of(2, 3), counts);
        s.add(3);
        clock.drain();
        assertEquals(List.of(false, true), has3);
    }

    @Test void notifiesPresenceOnlyForTheElementThatWasAddedOrRemoved() {
        ReactiveSet<String> s = new ReactiveSet<>(List.of("a"));
        AtomicInteger a = new AtomicInteger();
        AtomicInteger b = new AtomicInteger();
        reactor.add(() -> { a.incrementAndGet(); s.contains("a"); });
        reactor.add(() -> { b.incrementAndGet(); s.contains("b"); });
        clock.drain();
        s.add("b");
        clock.drain();
        assertEquals(1, a.get());
        assertEquals(2, b.get());
    }

    @Test void clearNotifiesElementsThatWerePresent() {
        ReactiveSet<String> s = new ReactiveSet<>(List.of("a"));
        AtomicInteger a = new AtomicInteger();
        AtomicInteger z = new AtomicInteger();
        reactor.add(() -> { a.incrementAndGet(); s.contains("a"); });
        reactor.add(() -> { z.incrementAndGet(); s.contains("z"); });
        clock.drain();
        s.clear();
        clock.drain();
        assertEquals(2, a.get());
        assertEquals(1, z.get());
    }

    @Test void anInstanceUpdateNotifiesTheWholeSetAndNotPresence() {
        Item first = new Item(1, "a");
        ReactiveSet<Item> s = new ReactiveSet<>(List.of(first), (a, b) -> a.id() == b.id());
        AtomicInteger whole = new AtomicInteger();
        AtomicInteger presence = new AtomicInteger();
        reactor.add(() -> { whole.incrementAndGet(); s.size(); });
        reactor.add(() -> { presence.incrementAndGet(); s.contains(first); });
        clock.drain();
        s.apply(List.of(new CollectionChanges.ElementChange<>(ChangeKind.UPDATED, new Item(1, "b"))));
        clock.drain();
        assertEquals(2, whole.get());
        assertEquals(1, presence.get());
    }

    @Test void doesNotSubscribeWhenCodeReadsAPicture() {
        ReactiveSet<Integer> s = new ReactiveSet<>(List.of(1));
        var picture = s.value();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> { runs.incrementAndGet(); picture.size(); });
        clock.drain();
        s.add(2);
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test void coalescesSeveralWrites() {
        ReactiveSet<Integer> s = new ReactiveSet<>();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> { runs.incrementAndGet(); s.size(); });
        clock.drain();
        s.add(1);
        s.add(2);
        assertEquals(1, runs.get());
        clock.drain();
        assertEquals(2, runs.get());
    }

    @Test void writerIsNotScheduledAgain() {
        ReactiveSet<Integer> s = new ReactiveSet<>();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> { if (runs.incrementAndGet() == 1) s.add(1); });
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test void pausedReadDoesNotSubscribe() {
        ReactiveSet<Integer> s = new ReactiveSet<>();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> { runs.incrementAndGet(); Reaction.pause(s::size); });
        clock.drain();
        s.add(1);
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test void disposedReactionDoesNotRun() {
        ReactiveSet<Integer> s = new ReactiveSet<>();
        AtomicInteger runs = new AtomicInteger();
        var r = reactor.add(() -> { runs.incrementAndGet(); s.size(); });
        clock.drain();
        s.add(1);
        r.dispose();
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test void reactorDisposeStopsRuns() {
        ReactiveSet<Integer> s = new ReactiveSet<>();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> { runs.incrementAndGet(); s.size(); });
        clock.drain();
        reactor.dispose();
        s.add(1);
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test void keepsAnOldPictureIntact() {
        ReactiveSet<Integer> s = new ReactiveSet<>(List.of(1));
        var before = s.value();
        s.add(2);
        assertEquals(1, before.size());
    }

    @Test void reusesThePictureWhenNothingChanges() {
        ReactiveSet<Integer> s = new ReactiveSet<>(List.of(1));
        var picture = s.value();
        assertFalse(s.add(1));
        assertSame(picture, s.value());
    }

    @Test void diffsAndTreatsNullPreviousAsEmpty() {
        ReactiveSet<Integer> s = new ReactiveSet<>(List.of(1));
        assertEquals(1, s.value().diff(null).size());
    }

    @Test void customEqualsPresenceSubscription() {
        ReactiveSet<Item> s = new ReactiveSet<>(List.of(), (a, b) -> a.id() == b.id());
        List<Boolean> seen = new ArrayList<>();
        reactor.add(() -> seen.add(s.contains(new Item(1, "q"))));
        clock.drain();
        s.add(new Item(1, "a"));
        clock.drain();
        assertEquals(List.of(false, true), seen);
        s.remove(new Item(1, "z"));
        clock.drain();
        assertEquals(List.of(false, true, false), seen);
    }
}
