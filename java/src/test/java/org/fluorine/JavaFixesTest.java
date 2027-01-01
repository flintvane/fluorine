package org.fluorine;

import static org.junit.jupiter.api.Assertions.*;

import java.lang.ref.WeakReference;
import java.time.Duration;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.atomic.AtomicInteger;
import org.fluorine.collections.*;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.Test;

/** Tests for the fixes after the Documentation pass over the Java examples. */
class JavaFixesTest {

    @AfterEach
    void cleanup() {
        Scheduler.setDefault(null);
        Scheduler.setClock(null);
        Reactive.setUnhandledException(null);
    }

    @Test
    void whenWithAnAlreadyTrueConditionFiresOnceOnAThreadedScheduler() throws Exception {
        for (int i = 0; i < 2000; i++) {
            Scheduler s = new Scheduler("when-" + i);
            Reactor reactor = new Reactor(s);
            Register<Integer> n = new Register<>(10);
            AtomicInteger fired = new AtomicInteger();
            reactor.when(() -> n.value() >= 5, fired::incrementAndGet);
            s.run(() -> {});
            n.setValue(11); // would re-run the wait if it had not disposed itself
            s.run(() -> {});
            s.shutdown();
            s.waitFinished();
            assertEquals(1, fired.get(), "iteration " + i);
        }
    }

    @Test
    void queueOnADisposedReactorDropsTheActionWithAndWithoutADelay() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor reactor = new Reactor(s);
        List<String> log = new ArrayList<>();
        reactor.queue(() -> log.add("before"));
        clock.drain();
        assertEquals(List.of("before"), log);

        reactor.dispose();
        reactor.queue(() -> log.add("immediate"));
        reactor.queue(() -> log.add("delayed-ms"), 50);
        reactor.queue(() -> log.add("delayed-duration"), Duration.ofMillis(50));
        clock.drain();
        clock.advance(100);
        assertEquals(List.of("before"), log);
        s.shutdown();
        clock.drain();
    }

    @Test
    void suspendHoldsWithoutQueueingARun() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor reactor = new Reactor(s);
        AtomicInteger runs = new AtomicInteger();
        Reaction r = reactor.add(runs::incrementAndGet);
        clock.drain();
        r.suspend(100);
        clock.advance(500);
        assertEquals(1, runs.get(), "suspend alone queues no run");
        r.trigger();
        clock.drain();
        assertEquals(2, runs.get(), "a later trigger runs once the suspension has ended");
        s.shutdown();
        clock.drain();
    }

    @Test
    void weakReactorStaysAliveWhileARegisterItsReactionReadsIsReachable() throws Exception {
        Scheduler s = new Scheduler("weak");
        Register<Integer> reg = new Register<>(0);
        WeakReference<Reactor> ref = subscribedWeakReactor(s, reg);
        for (int i = 0; i < 10; i++) {
            System.gc();
            Thread.sleep(10);
        }
        assertNotNull(ref.get(), "the register holds the reaction, which holds its weak reactor");
        reg.setValue(1);
        s.run(() -> {});

        reg = null;
        for (int i = 0; i < 60 && ref.get() != null; i++) {
            System.gc();
            Thread.sleep(10);
        }
        assertNull(ref.get(), "collected once nothing references it and its registers are gone");
        s.shutdown();
        s.waitFinished();
    }

    private static WeakReference<Reactor> subscribedWeakReactor(Scheduler s, Register<Integer> reg) {
        Reactor reactor = new Reactor(s, false);
        reactor.add(reg::value);
        s.run(() -> {});
        return new WeakReference<>(reactor);
    }

    @Test
    void constructingSortedAndHashedCollectionsInsideAReactionRecordsNothing() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor reactor = new Reactor(s);
        AtomicInteger runs = new AtomicInteger();
        ReactiveSortedSet<Integer>[] ss = new ReactiveSortedSet[1];
        ReactiveSortedDictionary<String, Integer>[] sd = new ReactiveSortedDictionary[1];
        ReactiveHashedSet<String>[] hs = new ReactiveHashedSet[1];
        ReactiveHashedDictionary<String, Integer>[] hd = new ReactiveHashedDictionary[1];
        reactor.add(() -> {
            runs.incrementAndGet();
            ss[0] = new ReactiveSortedSet<>(List.of(1, 2));
            sd[0] = new ReactiveSortedDictionary<>(java.util.Map.of("a", 1));
            hs[0] = new ReactiveHashedSet<>(List.of("x"));
            hd[0] = new ReactiveHashedDictionary<>(java.util.Map.of("k", 1));
        });
        clock.drain();
        assertEquals(1, runs.get());
        ss[0].add(3);
        sd[0].clear();
        hs[0].add("y");
        hd[0].clear();
        clock.drain();
        assertEquals(1, runs.get(), "creating a collection inside a reaction must not subscribe it");
        s.shutdown();
        clock.drain();
    }
}
