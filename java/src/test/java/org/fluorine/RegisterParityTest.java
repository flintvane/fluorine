package org.fluorine;

import static org.junit.jupiter.api.Assertions.*;

import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.atomic.AtomicInteger;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;

/** Case-by-case port of {@code js/test/register.test.js}. */
class RegisterParityTest {

    record Pair(int id, int n) {}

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
    void storesTheInitialValueAndDoesNotTrigger() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<String> reg = new Register<>("Ada");
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            reg.value();
        });
        assertEquals("Ada", reg.value());
        assertEquals(0, runs.get());
        clock.drain();
        assertEquals(1, runs.get());
        reg.setValue("Ada");
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void usesNullWhenNoInitialValueIsGiven() {
        Register<String> reg = new Register<>();
        assertNull(reg.value());
        assertFalse(reg.setValue(null));
    }

    @Test
    void keepsItsName() {
        Register<Integer> reg = new Register<>(1, "count");
        assertEquals("count", reg.name());
    }

    @Test
    void nanMatchesAndNegativeZeroDoesNotMatchZero() {
        Register<Double> reg = new Register<>(Double.NaN);
        assertFalse(reg.setValue(Double.NaN));
        Register<Double> signed = new Register<>(0.0);
        assertTrue(signed.setValue(-0.0));
        assertEquals(Double.doubleToRawLongBits(-0.0), Double.doubleToRawLongBits(signed.value()));
    }

    @Test
    void usesACustomEqualsFunction() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Pair> reg = new Register<>(new Pair(1, 0), (a, b) -> a.id() == b.id() && a.n() == b.n());
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            reg.value();
        });
        clock.drain();
        reg.setValue(new Pair(1, 0));
        clock.drain();
        assertEquals(1, runs.get());
        reg.setValue(new Pair(1, 1));
        clock.drain();
        assertEquals(2, runs.get());
    }

    @Test
    void letsAThrowingEqualsReachTheWriterAndStoresNothing() {
        Register<Integer> reg = new Register<>(1, (a, b) -> {
            throw new RuntimeException("bad equals");
        });
        RuntimeException error = assertThrows(RuntimeException.class, () -> reg.setValue(2));
        assertEquals("bad equals", error.getMessage());
        assertEquals(1, reg.value());
        assertEquals(0, errors.size());
    }

    @Test
    void setValueReportsWhetherTheValueChangedAndExchangeDoesNotSubscribe() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> reg = new Register<>(1);
        AtomicInteger runs = new AtomicInteger();
        reactor.add(() -> {
            runs.incrementAndGet();
            Register.ExchangeResult<Integer> result = reg.exchange(1);
            assertFalse(result.changed());
            assertEquals(1, result.oldValue());
        });
        clock.drain();
        assertEquals(1, runs.get());
        assertTrue(reg.setValue(2));
        assertFalse(reg.setValue(2));
        Register.ExchangeResult<Integer> swapped = reg.exchange(3);
        assertTrue(swapped.changed());
        assertEquals(2, swapped.oldValue());
        clock.drain();
        assertEquals(1, runs.get());
    }

    @Test
    void subscribesOnReadAndRerunsReadersWhenTheValueChanges() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Register<Integer> reg = new Register<>(0);
        List<Integer> seen = new ArrayList<>();
        reactor.add(() -> seen.add(reg.value()));
        clock.drain();
        reg.setValue(4);
        clock.drain();
        assertEquals(List.of(0, 4), seen);
    }

    @Test
    void rerunsReadersWhenTriggeredAndIgnoresAPausedRead() {
        Reactor reactor = new Reactor(new Scheduler("s", clock));
        Signal refresh = new Signal("refresh");
        AtomicInteger runs = new AtomicInteger();
        AtomicInteger pausedRuns = new AtomicInteger();
        Reaction named = reactor.add("watch", () -> {
            runs.incrementAndGet();
            refresh.recordRead();
        });
        reactor.add(() -> {
            pausedRuns.incrementAndGet();
            Reaction.pause(refresh::recordRead);
        });
        clock.drain();
        assertEquals("watch", named.name());
        assertEquals(1, runs.get());
        assertEquals(1, pausedRuns.get());
        refresh.triggerReactions();
        clock.drain();
        assertEquals(2, runs.get());
        assertEquals(1, pausedRuns.get());
        refresh.recordRead();
        refresh.triggerReactions();
        clock.drain();
        assertEquals(3, runs.get());
        assertEquals(1, pausedRuns.get());
    }
}
