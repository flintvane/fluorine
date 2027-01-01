package org.fluorine.collections;

import static org.junit.jupiter.api.Assertions.*;

import java.util.ArrayList;
import java.util.List;
import java.util.NoSuchElementException;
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

/** Case-by-case port of {@code js/test/reactiveQueue.test.js}. */
class ReactiveQueueParityTest {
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

    @Test
    void startsEmptyOrFromAnIterable() {
        assertEquals(0, new ReactiveQueue<String>().size());
        ReactiveQueue<String> q = new ReactiveQueue<>(List.of("a", "b"));
        assertEquals(2, q.size());
        assertEquals("a", q.peek());
    }

    @Test
    void copiesAnIterableKeepsDuplicatesAndIgnoresLaterEdits() {
        List<String> src = new ArrayList<>(List.of("a", "a"));
        ReactiveQueue<String> q = new ReactiveQueue<>(src);
        src.add("b");
        assertEquals(2, q.size());
    }

    @Test
    void rejectsNull() {
        assertThrows(NullPointerException.class, () -> new ReactiveQueue<String>(null));
    }

    @Test
    void refusesWholeQueueAssignment() {
        ReactiveQueue<String> q = new ReactiveQueue<>();
        assertThrows(ReactiveException.class, () -> q.setValue(q.value()));
    }

    @Test
    void doesNotSubscribeWhileConstructed() {
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> { runs.incrementAndGet(); new ReactiveQueue<>(List.of("a")); });
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void isFirstInFirstOutAndCanAddOrTakeAtEitherEnd() {
        ReactiveQueue<String> q = new ReactiveQueue<>();
        q.pushBack("b");
        q.pushFront("a");
        q.pushBack("c");
        assertEquals("a", q.popFront());
        assertEquals("c", q.popBack());
        assertEquals("b", q.popFront());
    }

    @Test
    void distinguishesAnEmptyPopFromStoredValues() {
        ReactiveQueue<String> q = new ReactiveQueue<>();
        assertTrue(q.tryPopFront().isEmpty());
        q.pushBack("");
        assertTrue(q.contains(""));
        assertEquals(java.util.Optional.of(""), q.tryPopFront());
        assertTrue(q.tryPopBack().isEmpty());
    }

    @Test
    void clearsEveryElementAndLeavesAnEmptyQueueAlone() {
        ReactiveQueue<String> q = new ReactiveQueue<>(List.of("a"));
        q.clear();
        assertEquals(0, q.size());
        q.clear();
        assertEquals(0, q.size());
    }

    @Test
    void takesEachElementOnceFromEitherEnd() {
        ReactiveQueue<Integer> q = new ReactiveQueue<>(List.of(1, 2, 3));
        assertEquals(1, q.popFront());
        assertEquals(3, q.popBack());
        assertEquals(2, q.popFront());
        assertThrows(NoSuchElementException.class, q::popFront);
    }

    @Test
    void wakesTheHeadOnlyWhenThatEndChanges() {
        ReactiveQueue<String> q = new ReactiveQueue<>(List.of("a", "b"));
        AtomicInteger head = new AtomicInteger();
        AtomicInteger tail = new AtomicInteger();
        AtomicInteger count = new AtomicInteger();
        reactor.add(() -> { head.incrementAndGet(); q.peek(); });
        reactor.add(() -> { tail.incrementAndGet(); q.peekBack(); });
        reactor.add(() -> { count.incrementAndGet(); q.size(); });
        clock.drain();
        q.pushBack("c");
        clock.drain();
        assertEquals(1, head.get());
        assertEquals(2, tail.get());
        assertEquals(2, count.get());
    }

    @Test
    void takesBufferedItemsOnePerRunAndRunsOnceMoreWhenThePopFindsTheQueueEmpty() {
        ReactiveQueue<String> q = new ReactiveQueue<>(List.of("a", "b"));
        List<String> taken = new ArrayList<>();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            var item = q.tryPopFront();
            item.ifPresent(taken::add);
        });
        clock.drain();
        assertEquals(List.of("a", "b"), taken);
        assertEquals(3, runs.get());
    }

    @Test
    void followsTheSameRunCountsAtTheTail() {
        ReactiveQueue<String> q = new ReactiveQueue<>(List.of("a", "b"));
        List<String> taken = new ArrayList<>();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            q.tryPopBack().ifPresent(taken::add);
        });
        clock.drain();
        assertEquals(List.of("b", "a"), taken);
        assertEquals(3, runs.get());
    }

    @Test
    void wakesAWaitingReaderAtEitherEndWhenAnElementIsAddedToAnEmptyQueue() {
        ReactiveQueue<String> q = new ReactiveQueue<>();
        AtomicInteger front = new AtomicInteger();
        AtomicInteger back = new AtomicInteger();
        reactor.add(() -> { front.incrementAndGet(); q.tryPopFront(); });
        reactor.add(() -> { back.incrementAndGet(); q.tryPeek(); });
        clock.drain();
        q.pushBack("a");
        clock.drain();
        assertTrue(front.get() >= 2);
        assertTrue(back.get() >= 2);
    }

    @Test
    void subscribesCountIncludingWhileEmptyAndAgainOnEverySizeChange() {
        ReactiveQueue<String> q = new ReactiveQueue<>();
        List<Integer> seen = new ArrayList<>();
        reactor.add(() -> seen.add(q.size()));
        clock.drain();
        q.pushBack("a");
        clock.drain();
        q.popFront();
        clock.drain();
        assertEquals(List.of(0, 1, 0), seen);
    }

    @Test
    void subscribesAnEmptyPopThatThrowsThenDeliversTheNextPush() {
        ReactiveQueue<String> q = new ReactiveQueue<>();
        AtomicInteger runs = new AtomicInteger();
        List<String> seen = new ArrayList<>();
        reactor.add(() -> {
            runs.incrementAndGet();
            seen.add(q.popFront());
        });
        clock.drain();
        assertEquals(1, errors.size());
        q.pushBack("a");
        clock.drain();
        assertEquals(List.of("a"), seen);
    }

    @Test
    void stillSchedulesAFollowUpWhenTheSameRunPushesAndThenPops() {
        ReactiveQueue<String> q = new ReactiveQueue<>();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            int n = runs.incrementAndGet();
            if (n == 1) {
                q.pushBack("a");
                q.tryPopFront();
            } else {
                q.tryPopFront();
            }
        });
        clock.drain();
        assertTrue(runs.get() >= 2);
    }

    @Test
    void dropsTheHeadWatchWhenALaterRunDoesNotPop() {
        ReactiveQueue<String> q = new ReactiveQueue<>();
        AtomicInteger runs = new AtomicInteger();
        AtomicInteger phase = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            if (phase.get() == 0) q.tryPopFront();
            else q.size();
        });
        clock.drain();
        phase.set(1);
        q.pushBack("a");
        clock.drain();
        int after = runs.get();
        q.pushBack("b");
        clock.drain();
        assertEquals(after + 1, runs.get());
    }

    @Test
    void aPausedPopConsumesTheElementAndDoesNotSubscribe() {
        ReactiveQueue<String> q = new ReactiveQueue<>(List.of("a"));
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            Reaction.pause(q::tryPopFront);
        });
        clock.drain();
        assertEquals(0, q.size());
        q.pushBack("b");
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void doesNotRunADisposedReaction() {
        ReactiveQueue<String> q = new ReactiveQueue<>();
        AtomicInteger runs = new AtomicInteger();
        var reaction = reactor.add(() -> { runs.incrementAndGet(); q.size(); });
        clock.drain();
        q.pushBack("a");
        reaction.dispose();
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void doesNotRunReactionsAfterTheReactorIsDisposed() {
        ReactiveQueue<String> q = new ReactiveQueue<>();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> { runs.incrementAndGet(); q.size(); });
        clock.drain();
        reactor.dispose();
        q.pushBack("a");
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void aReactionThatOnlyWritesIsNotScheduledAgain() {
        ReactiveQueue<String> q = new ReactiveQueue<>();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> { if (runs.incrementAndGet() == 1) q.pushBack("a"); });
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void seesTheFinalCountWhenARunChangesTheSizeSeveralTimes() {
        ReactiveQueue<String> q = new ReactiveQueue<>();
        List<Integer> seen = new ArrayList<>();
        reactor.add(() -> seen.add(q.size()));
        clock.drain();
        q.pushBack("a");
        q.pushBack("b");
        clock.drain();
        assertEquals(List.of(0, 2), seen);
    }

    @Test
    void coalescesSeveralWritesIntoOneScheduledRun() {
        ReactiveQueue<String> q = new ReactiveQueue<>();
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> { runs.incrementAndGet(); q.size(); });
        clock.drain();
        q.pushBack("a");
        q.pushBack("b");
        assertEquals(1, runs.get());
        clock.drain();
        assertEquals(2, runs.get());
    }

    @Test
    void sharesItemsBetweenReactionsSoEachElementIsTakenOnce() {
        ReactiveQueue<String> q = new ReactiveQueue<>();
        List<String> taken = new ArrayList<>();
        reactor.add(() -> q.tryPopFront().ifPresent(taken::add));
        reactor.add(() -> q.tryPopFront().ifPresent(taken::add));
        clock.drain();
        q.pushBack("a");
        q.pushBack("b");
        clock.drain();
        assertEquals(2, taken.size());
        assertNotEquals(taken.get(0), taken.get(1));
    }
}
