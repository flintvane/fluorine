package org.fluorine;

import static org.junit.jupiter.api.Assertions.*;

import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicInteger;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;

/** Case-by-case port of {@code js/test/semantics.test.js}. */
class SemanticsParityTest {

    static final class Token implements AutoCloseable {
        final int id;
        boolean disposed;

        Token(int id) {
            this.id = id;
        }

        @Override
        public void close() {
            disposed = true;
        }
    }

    private final List<Throwable> errors = new ArrayList<>();
    private FakeClock clock;

    @BeforeEach
    void setUp() {
        clock = new FakeClock();
        Reactive.setUnhandledException(errors::add);
    }

    @AfterEach
    void cleanup() {
        Scheduler.setDefault(null);
        Scheduler.setClock(null);
        Reactive.setUnhandledException(null);
    }

    @Test
    void updatesAComputedRegisterOnlyWhenTheResultChanges() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> source = new Register<>(2);
        Register<Integer> dest = new Register<>(0);
        AtomicInteger computedRuns = new AtomicInteger();
        AtomicInteger downstream = new AtomicInteger();
        Reaction reaction = reactor.computed(dest, () -> {
            computedRuns.incrementAndGet();
            return source.value() / 2;
        });
        reactor.add(() -> {
            downstream.incrementAndGet();
            dest.value();
        });
        clock.drain();
        assertEquals(1, dest.value());
        assertEquals(1, computedRuns.get());
        assertEquals(1, downstream.get());

        source.setValue(3);
        clock.drain();
        assertEquals(1, dest.value());
        assertEquals(2, computedRuns.get());
        assertEquals(1, downstream.get());

        source.setValue(4);
        clock.drain();
        assertEquals(2, dest.value());
        assertEquals(2, downstream.get());

        reaction.dispose();
        source.setValue(10);
        clock.drain();
        assertEquals(2, dest.value());
        assertEquals(3, computedRuns.get());
    }

    @Test
    void disposesAReplacedComputedValueAfterTheWrite() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> source = new Register<>(1);
        Token first = new Token(1);
        Register<Token> dest = new Register<>(first);
        List<int[]> seen = new ArrayList<>();
        reactor.add(() -> {
            Token value = dest.value();
            seen.add(new int[] {value.id, value.disposed ? 1 : 0});
        });
        reactor.computed(dest, () -> new Token(source.value()), true);
        clock.drain();
        assertTrue(first.disposed);
        assertEquals(1, seen.get(seen.size() - 1)[0]);
        assertEquals(0, seen.get(seen.size() - 1)[1]);
        source.setValue(1);
        clock.drain();
        assertEquals(1, dest.value().id);
    }

    @Test
    void leavesTheComputedRegisterUnchangedWhenTheFunctionThrows() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> source = new Register<>(1);
        Register<Integer> dest = new Register<>(5);
        AtomicBoolean fail = new AtomicBoolean(true);
        reactor.computed(dest, () -> {
            int value = source.value();
            if (fail.get()) throw new RuntimeException("compute");
            return value * 2;
        });
        clock.drain();
        assertEquals(5, dest.value());
        assertEquals(1, errors.size());
        fail.set(false);
        source.setValue(3);
        clock.drain();
        assertEquals(6, dest.value());
    }

    @Test
    void recordsNothingWhenTheSameFunctionIsCalledOutsideAReaction() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> reg = new Register<>(0);
        AtomicInteger runs = new AtomicInteger();
        java.util.function.Supplier<Integer> read = () -> {
            runs.incrementAndGet();
            return reg.value();
        };
        assertEquals(0, read.get());
        reactor.add(() -> read.get());
        clock.drain();
        assertEquals(2, runs.get());
        reg.setValue(1);
        clock.drain();
        assertEquals(3, runs.get());
    }

    @Test
    void queuesAReactionCreatedByAnotherReaction() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        AtomicInteger created = new AtomicInteger();
        reactor.add(() -> {
            if (created.get() > 0) return;
            created.incrementAndGet();
            reactor.add(created::incrementAndGet);
        });
        clock.drain();
        assertEquals(2, created.get());
        clock.drain();
        assertEquals(2, created.get());
    }

    @Test
    void attributesAReadInsideEqualsToTheRunningReaction() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> other = new Register<>(0);
        Register<Integer> reg = new Register<>(0, (next, prev) -> {
            other.value();
            return java.util.Objects.equals(next, prev);
        });
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            if (runs.incrementAndGet() == 1) reg.setValue(1);
        });
        clock.drain();
        assertEquals(1, runs.get());
        other.setValue(1);
        clock.drain();
        assertEquals(2, runs.get());
    }

    @Test
    void queuesEveryReaderWithoutChangingTheValue() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> reg = new Register<>(1, "shadow");
        List<Integer> seen = new ArrayList<>();
        reactor.add(() -> {
            reg.recordRead();
            seen.add(reg.value());
        });
        clock.drain();
        reg.triggerReactions();
        clock.drain();
        assertEquals(List.of(1, 1), seen);
        assertEquals("shadow", reg.name());
    }

    @Test
    void doesNotSubscribeDuringATrigger() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> reg = new Register<>(0);
        AtomicInteger runs = new AtomicInteger();
        reactor.add(runs::incrementAndGet);
        clock.drain();
        reg.triggerReactions();
        clock.drain();
        assertEquals(1, runs.get());
    }
}
