package org.fluorine;

import static org.junit.jupiter.api.Assertions.*;

import java.lang.ref.WeakReference;
import java.time.Duration;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicInteger;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.Test;

class SchedulerTest {

    @AfterEach
    void cleanup() {
        Scheduler.setDefault(null);
        Scheduler.setClock(null);
        Reactive.setUnhandledException(null);
    }

    @Test
    void constructorValidationAndDefaultScheduler() {
        assertThrows(ReactiveException.class, () -> new Scheduler("   "));
        assertThrows(ReactiveException.class, () -> new Scheduler("bad", null, -1, 64));
        assertThrows(ReactiveException.class, () -> new Scheduler("bad", null, 8, 0));
        assertThrows(ReactiveException.class, () -> new Reactor());

        FakeClock clock = new FakeClock();
        Scheduler def = new Scheduler("def", clock);
        Scheduler.setDefault(def);
        Reactor rx = new Reactor();
        assertSame(def, rx.scheduler());
        Reactor rxNull = new Reactor((Scheduler) null);
        assertSame(def, rxNull.scheduler());
        def.shutdown();
        clock.drain();
    }

    @Test
    void threadedSchedulerSupportsBlockingRunAndExceptionPropagation() {
        Scheduler s = new Scheduler("worker");
        try {
            String threadName = s.run(() -> {
                assertSame(s, Scheduler.current());
                return Thread.currentThread().getName();
            });
            assertEquals("fluorine-worker", threadName);

            assertThrows(IllegalStateException.class, () -> s.run(() -> {
                throw new IllegalStateException("sync-err");
            }));

            // Nested run on same scheduler runs inline
            int nested = s.run(() -> s.run(() -> 99));
            assertEquals(99, nested);
        } finally {
            s.shutdown();
            assertTrue(s.waitFinished(Duration.ofSeconds(5)));
            assertTrue(s.isFinished());
        }
    }

    @Test
    void batchingYieldsAfterMaxBatchItems() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler("batched", clock, 8.0, 4);
        AtomicInteger ran = new AtomicInteger();
        for (int i = 0; i < 10; i++) {
            s.queue(ran::incrementAndGet);
        }
        // flush runs microtasks only -> first batch of 4, then yields to timer
        clock.flush();
        assertEquals(4, ran.get());

        // drain fires timers at t=0 -> runs remaining batches
        clock.drain();
        assertEquals(10, ran.get());
        s.shutdown();
        clock.drain();
    }

    @Test
    void unhandledExceptionHandlerReceivesErrorsAndThrowingHandlerDoesNotCrash() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        List<String> caught = new ArrayList<>();
        Reactive.setUnhandledException(e -> {
            caught.add(e.getMessage());
            if ("throw-handler".equals(e.getMessage())) {
                throw new RuntimeException("handler-failed");
            }
        });

        AtomicBoolean secondRan = new AtomicBoolean();
        rx.add(() -> { throw new RuntimeException("throw-handler"); });
        rx.add(() -> secondRan.set(true));
        clock.drain();

        assertEquals(List.of("throw-handler"), caught);
        assertTrue(secondRan.get());
        s.shutdown();
        clock.drain();
    }

    @Test
    void reactiveShutdownStopsAllSchedulersAndDisposesReactors() {
        Scheduler s1 = new Scheduler("t1");
        FakeClock clock = new FakeClock();
        Scheduler s2 = new Scheduler("f2", clock);
        Reactor r1 = new Reactor(s1);
        Reactor r2 = new Reactor(s2);

        Reactive.shutdown();
        assertTrue(s1.isFinished());
        assertTrue(r1.isDisposed());
        assertTrue(s2.isFinishing());
        clock.drain();
        assertTrue(s2.isFinished());
        assertTrue(r2.isDisposed());
    }

    @Test
    void executorSchedulerRunsOnSuppliedExecutor() throws Exception {
        ExecutorService exec = Executors.newSingleThreadExecutor(r -> new Thread(r, "custom-exec"));
        ExecutorScheduler s = new ExecutorScheduler("exec", exec);
        try {
            String tName = s.run(() -> Thread.currentThread().getName());
            assertEquals("custom-exec", tName);

            Register<Integer> reg = new Register<>(1);
            Reactor rx = new Reactor(s);
            CountDownLatch latch = new CountDownLatch(1);
            rx.add(() -> {
                if (reg.value() == 2) {
                    latch.countDown();
                }
            });
            reg.setValue(2);
            assertTrue(latch.await(5, TimeUnit.SECONDS));
        } finally {
            s.shutdown();
            assertTrue(s.waitFinished(Duration.ofSeconds(5)));
            exec.shutdownNow();
        }
    }

    @Test
    void weakReactorCanBeGarbageCollectedWhenUnreferenced() throws Exception {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler("weak-test", clock);
        WeakReference<Reactor> weakRef = createWeakReactor(s);

        for (int i = 0; i < 40 && weakRef.get() != null; i++) {
            System.gc();
            Thread.sleep(10);
        }
        assertNull(weakRef.get(), "Weak reactor should be eligible for GC when unreferenced");

        // Draining after GC does not crash even though reaction was queued
        clock.drain();
        s.shutdown();
        clock.drain();
    }

    private static WeakReference<Reactor> createWeakReactor(Scheduler s) {
        Reactor rx = new Reactor(s, false);
        rx.add(() -> {});
        return new WeakReference<>(rx);
    }
}
