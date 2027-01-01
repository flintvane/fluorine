package org.fluorine;

import static org.junit.jupiter.api.Assertions.*;

import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicInteger;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.Test;

class ReactionTest {

    @AfterEach
    void cleanup() {
        Scheduler.setDefault(null);
        Scheduler.setClock(null);
        Reactive.setUnhandledException(null);
    }

    @Test
    void dynamicDependenciesFollowBranchAndDropUnused() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<Boolean> showLast = new Register<>(true);
        Register<String> first = new Register<>("Ada");
        Register<String> last = new Register<>("Lovelace");
        List<String> seen = new ArrayList<>();

        rx.add(() -> {
            if (showLast.value()) {
                seen.add(first.value() + " " + last.value());
            } else {
                seen.add(first.value());
            }
        });
        clock.drain();
        assertEquals(List.of("Ada Lovelace"), seen);

        showLast.setValue(false);
        clock.drain();
        assertEquals(List.of("Ada Lovelace", "Ada"), seen);

        // Changing last must no longer trigger
        last.setValue("Byron");
        clock.drain();
        assertEquals(List.of("Ada Lovelace", "Ada"), seen);

        // Re-enabling subscribes again
        showLast.setValue(true);
        clock.drain();
        assertEquals(List.of("Ada Lovelace", "Ada", "Ada Byron"), seen);
        s.shutdown();
        clock.drain();
    }

    @Test
    void pauseTryWithResourcesAndCallablesAreReentrantAndKeepNormalReads() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<Integer> a = new Register<>(1);
        Register<Integer> b = new Register<>(2);
        Register<Integer> c = new Register<>(3);
        AtomicInteger runs = new AtomicInteger();

        rx.add(() -> {
            runs.incrementAndGet();
            assertNotNull(Reaction.current());
            assertTrue(Reaction.isRecording());
            a.value(); // recorded
            try (PauseScope p1 = Reaction.pause()) {
                assertFalse(Reaction.isRecording());
                b.value(); // paused
                try (PauseScope p2 = Reaction.pause()) {
                    assertFalse(Reaction.isRecording());
                    c.value(); // nested pause
                }
                // Still paused until outer p1 closes
                assertFalse(Reaction.isRecording());
                a.value(); // paused read doesn't cancel earlier normal read
            }
            assertTrue(Reaction.isRecording());
        });
        clock.drain();
        assertEquals(1, runs.get());

        b.setValue(20);
        c.setValue(30);
        clock.drain();
        assertEquals(1, runs.get());

        a.setValue(10);
        clock.drain();
        assertEquals(2, runs.get());
        s.shutdown();
        clock.drain();
    }

    @Test
    void pauseScopeDoubleCloseStaleCloseAndUndisposedEndWithRun() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<Integer> a = new Register<>(1);
        Register<Integer> b = new Register<>(2);
        List<PauseScope> leaked = new ArrayList<>();
        AtomicInteger runs = new AtomicInteger();

        rx.add(() -> {
            int n = runs.incrementAndGet();
            if (n == 1) {
                a.value();
                PauseScope p = Reaction.pause();
                p.close();
                p.close(); // second close is a no-op
                assertTrue(Reaction.isRecording());
                leaked.add(Reaction.pause()); // intentionally unclosed
                b.value(); // not recorded
            } else {
                // New run starts recording despite leaked scope from run 1
                assertTrue(Reaction.isRecording());
                try (PauseScope p2 = Reaction.pause()) {
                    // Closing stale scope from run 1 must not resume run 2's pause
                    leaked.get(0).close();
                    assertFalse(Reaction.isRecording());
                }
                assertTrue(Reaction.isRecording());
                b.value();
            }
        });
        clock.drain();
        assertEquals(1, runs.get());

        b.setValue(20);
        clock.drain();
        assertEquals(1, runs.get());

        a.setValue(10);
        clock.drain();
        assertEquals(2, runs.get());

        b.setValue(30);
        clock.drain();
        assertEquals(3, runs.get());
        s.shutdown();
        clock.drain();
    }

    @Test
    void pauseSupplierRestoresOnExceptionAndOutsideReactionIsNoop() {
        assertFalse(Reaction.isRecording());
        assertNull(Reaction.current());
        try (PauseScope p = Reaction.pause()) {
            assertFalse(Reaction.isRecording());
        }
        assertEquals(42, Reaction.pause(() -> 42));

        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<Integer> after = new Register<>(0);
        AtomicInteger runs = new AtomicInteger();
        rx.add(() -> {
            runs.incrementAndGet();
            assertThrows(IllegalStateException.class, () ->
                Reaction.pause((java.util.function.Supplier<Integer>) () -> {
                    throw new IllegalStateException("boom");
                }));
            assertTrue(Reaction.isRecording());
            after.value();
        });
        clock.drain();
        assertEquals(1, runs.get());

        after.setValue(1);
        clock.drain();
        assertEquals(2, runs.get());
        s.shutdown();
        clock.drain();
    }

    @Test
    void writesWhilePausedStillTriggerOtherReactions() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<Integer> src = new Register<>(1);
        Register<Integer> dst = new Register<>(0);
        List<Integer> observed = new ArrayList<>();

        rx.add(() -> observed.add(dst.value()));
        rx.add(() -> {
            int v = src.value();
            Reaction.pause(() -> dst.setValue(v * 10));
        });
        clock.drain();
        assertEquals(List.of(0, 10), observed);

        src.setValue(2);
        clock.drain();
        assertEquals(List.of(0, 10, 20), observed);
        s.shutdown();
        clock.drain();
    }

    @Test
    void ownWriteSeenAtOnceAndQueuesOneLaterRunAndSelfTriggerGoesToEnd() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<Integer> x = new Register<>(0);
        Register<Integer> y = new Register<>(0);
        List<String> log = new ArrayList<>();

        rx.add("r1", () -> {
            int v = x.value();
            log.add("r1:" + v);
            if (v == 1) {
                x.setValue(2);
                assertEquals(2, x.value());
            }
        });
        rx.add("r2", () -> {
            log.add("r2:" + y.value());
        });
        clock.drain();
        log.clear();

        // Trigger r1 then r2; r1 writes x=2 (self-trigger) which goes AFTER r2
        x.setValue(1);
        y.setValue(1);
        clock.drain();
        assertEquals(List.of("r1:1", "r2:1", "r1:2"), log);
        s.shutdown();
        clock.drain();
    }

    @Test
    void coalescingPreservesFirstQueuePositionAndMultipleWritesSeenTogether() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<Integer> a = new Register<>(0);
        Register<Integer> b = new Register<>(0);
        List<String> order = new ArrayList<>();

        rx.add("first", () -> order.add("first:" + a.value() + "," + b.value()));
        rx.add("second", () -> order.add("second:" + b.value()));
        clock.drain();
        order.clear();

        a.setValue(1); // queues first
        b.setValue(1); // queues second, first already queued (keeps earlier position)
        a.setValue(2); // coalesces into first
        clock.drain();
        assertEquals(List.of("first:2,1", "second:1"), order);
        s.shutdown();
        clock.drain();
    }

    @Test
    void disposalDropsSubscriptionsAndSkipsAlreadyQueuedRunAndNullActionsIgnored() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<Integer> a = new Register<>(0);
        AtomicInteger runs = new AtomicInteger();

        Reaction r = rx.add(() -> {
            a.value();
            runs.incrementAndGet();
        });
        rx.add((Runnable) null); // null action treated as empty
        s.queue((Runnable) null);
        clock.drain();
        assertEquals(1, runs.get());

        a.setValue(1); // queues r
        r.dispose();   // cancels queued run and drops subscriptions
        clock.drain();
        assertEquals(1, runs.get());
        assertTrue(r.isDisposed());

        a.setValue(2);
        clock.drain();
        assertEquals(1, runs.get());
        s.shutdown();
        clock.drain();
    }

    @Test
    void computedUpdatesRegisterAndDisposesReplacedCloseables() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<Integer> n = new Register<>(1);
        AtomicBoolean closed1 = new AtomicBoolean();
        AtomicBoolean closed2 = new AtomicBoolean();

        record Resource(int id, AtomicBoolean flag) implements AutoCloseable {
            @Override
            public void close() {
                flag.set(true);
            }
        }

        Register<Resource> out = new Register<>();
        rx.computed(out, () -> new Resource(n.value(), n.value() == 1 ? closed1 : closed2), true);
        clock.drain();
        assertEquals(1, out.value().id());
        assertFalse(closed1.get());

        n.setValue(2);
        clock.drain();
        assertEquals(2, out.value().id());
        assertTrue(closed1.get());
        assertFalse(closed2.get());
        s.shutdown();
        clock.drain();
    }
}
