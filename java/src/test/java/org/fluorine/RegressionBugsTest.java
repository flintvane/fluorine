package org.fluorine;

import static org.junit.jupiter.api.Assertions.*;

import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.concurrent.atomic.AtomicReference;
import org.fluorine.collections.*;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.Test;

/** Regression tests for the bugs the Python port had. */
class RegressionBugsTest {

    @AfterEach
    void cleanup() {
        Scheduler.setDefault(null);
        Scheduler.setClock(null);
        Reactive.setUnhandledException(null);
    }

    @Test
    void readsOnAnotherThreadStartedInsideReactionDoNotSubscribe() throws Exception {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<Integer> a = new Register<>(0);
        Register<Integer> b = new Register<>(0);
        List<Integer> runs = new ArrayList<>();
        rx.add(() -> {
            runs.add(a.value());
            Thread t = new Thread(() -> b.value());
            t.start();
            try {
                t.join();
            } catch (InterruptedException e) {
                throw new RuntimeException(e);
            }
        });
        clock.drain();
        assertEquals(List.of(0), runs);
        b.setValue(1);
        clock.drain();
        assertEquals(List.of(0), runs, "a read on another thread must not subscribe the reaction");
        a.setValue(1);
        clock.drain();
        assertEquals(List.of(0, 1), runs);
        s.shutdown();
        clock.drain();
    }

    @Test
    void readsInCompletableFutureStartedInsideReactionDoNotSubscribe() throws Exception {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<Integer> a = new Register<>(0);
        Register<Integer> b = new Register<>(0);
        List<Integer> runs = new ArrayList<>();
        AtomicReference<CompletableFuture<Void>> fut = new AtomicReference<>();
        rx.add(() -> {
            runs.add(a.value());
            fut.set(CompletableFuture.runAsync(b::value));
        });
        clock.drain();
        fut.get().get(5, TimeUnit.SECONDS);
        assertEquals(List.of(0), runs);
        b.setValue(1);
        clock.drain();
        assertEquals(List.of(0), runs, "a read in a CompletableFuture must not subscribe the reaction");
        a.setValue(1);
        clock.drain();
        assertEquals(List.of(0, 1), runs);
        s.shutdown();
        clock.drain();
    }

    @Test
    void readsAfterTheRunEndedDoNotSubscribeEvenWhenRunLaterOnSameThread() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<Integer> a = new Register<>(0);
        Register<Integer> b = new Register<>(0);
        List<Integer> runs = new ArrayList<>();
        AtomicReference<Runnable> later = new AtomicReference<>();
        rx.add(() -> {
            runs.add(a.value());
            later.set(b::value); // captured during the run, executed after it
        });
        clock.drain();
        later.get().run();
        b.setValue(1);
        clock.drain();
        assertEquals(List.of(0), runs, "a read after the run ended must not subscribe");
        a.setValue(1);
        clock.drain();
        assertEquals(List.of(0, 1), runs);
        s.shutdown();
        clock.drain();
    }

    @Test
    void dictionaryContainsKeySubscribesToPresenceOnly() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        ReactiveDictionary<String, Integer> d = new ReactiveDictionary<>(Map.of("a", 1));
        List<Boolean> presence = new ArrayList<>();
        List<Integer> values = new ArrayList<>();
        rx.add(() -> presence.add(d.containsKey("a")));
        rx.add(() -> values.add(d.get("a")));
        clock.drain();

        d.set("a", 2);
        clock.drain();
        assertEquals(List.of(true), presence, "replacing a value must not wake presence readers");
        assertEquals(List.of(1, 2), values);

        d.remove("a");
        clock.drain();
        assertEquals(List.of(true, false), presence);
        d.set("a", 3);
        clock.drain();
        assertEquals(List.of(true, false, true), presence);
        d.putAll(Map.of("a", 4));
        clock.drain();
        assertEquals(List.of(true, false, true), presence);
        d.replaceAll(Map.of("a", 5));
        clock.drain();
        assertEquals(List.of(true, false, true), presence);
        d.replaceAll(Map.of("b", 1));
        clock.drain();
        assertEquals(List.of(true, false, true, false), presence);
        d.clear();
        clock.drain();
        assertEquals(List.of(true, false, true, false), presence);
        s.shutdown();
        clock.drain();
    }

    @Test
    void sortedDictionaryContainsKeySubscribesToPresenceOnly() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        ReactiveSortedDictionary<String, Integer> d = new ReactiveSortedDictionary<>(Map.of("a", 1));
        List<Boolean> presence = new ArrayList<>();
        List<Integer> values = new ArrayList<>();
        rx.add(() -> presence.add(d.containsKey("a")));
        rx.add(() -> values.add(d.get("a")));
        clock.drain();
        d.set("a", 2);
        clock.drain();
        assertEquals(List.of(true), presence);
        assertEquals(List.of(1, 2), values);
        d.putAll(Map.of("a", 3));
        clock.drain();
        assertEquals(List.of(true), presence);
        d.replaceAll(Map.of("a", 4));
        clock.drain();
        assertEquals(List.of(true), presence);
        d.remove("a");
        clock.drain();
        assertEquals(List.of(true, false), presence);
        d.set("a", 5);
        clock.drain();
        assertEquals(List.of(true, false, true), presence);
        d.clear();
        clock.drain();
        assertEquals(List.of(true, false, true, false), presence);
        s.shutdown();
        clock.drain();
    }

    @Test
    void hashedDictionaryContainsKeySubscribesToPresenceOnly() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        ReactiveHashedDictionary<String, Integer> d = new ReactiveHashedDictionary<>(Map.of("a", 1));
        List<Boolean> presence = new ArrayList<>();
        List<Integer> values = new ArrayList<>();
        rx.add(() -> presence.add(d.containsKey("a")));
        rx.add(() -> values.add(d.get("a")));
        clock.drain();
        d.set("a", 2);
        clock.drain();
        assertEquals(List.of(true), presence);
        assertEquals(List.of(1, 2), values);
        d.putAll(Map.of("a", 3));
        clock.drain();
        assertEquals(List.of(true), presence);
        d.replaceAll(Map.of("a", 4));
        clock.drain();
        assertEquals(List.of(true), presence);
        d.remove("a");
        clock.drain();
        assertEquals(List.of(true, false), presence);
        d.set("a", 5);
        clock.drain();
        assertEquals(List.of(true, false, true), presence);
        d.clear();
        clock.drain();
        assertEquals(List.of(true, false, true, false), presence);
        s.shutdown();
        clock.drain();
    }

    @Test
    void multiDictionaryContainsKeySubscribesToPresenceOnly() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        ReactiveMultiDictionary<String, Integer> md = new ReactiveMultiDictionary<>();
        md.add("a", 1);
        List<Boolean> presence = new ArrayList<>();
        rx.add(() -> presence.add(md.containsKey("a")));
        clock.drain();
        md.add("a", 2); // key stays present
        clock.drain();
        assertEquals(List.of(true), presence);
        md.remove("a", 2); // key stays present
        clock.drain();
        assertEquals(List.of(true), presence);
        md.remove("a", 1); // last value: key disappears
        clock.drain();
        assertEquals(List.of(true, false), presence);
        md.addAll(List.of(new CollectionChanges.KeyValue<>("a", 7)));
        clock.drain();
        assertEquals(List.of(true, false, true), presence);
        md.removeKey("a");
        clock.drain();
        assertEquals(List.of(true, false, true, false), presence);
        s.shutdown();
        clock.drain();
    }

    @Test
    void computedRejectsEveryReactiveCollectionUpFront() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        List<Register<?>> collections = List.of(
            new ReactiveList<Integer>(), new ReactiveArray<Integer>(2, 0), new ReactiveQueue<Integer>(),
            new ReactiveSet<Integer>(), new ReactiveSortedSet<Integer>(), new ReactiveHashedSet<Integer>(),
            new ReactiveDictionary<String, Integer>(), new ReactiveSortedDictionary<String, Integer>(),
            new ReactiveHashedDictionary<String, Integer>(), new ReactiveMultiDictionary<String, Integer>());
        for (Register<?> c : collections) {
            @SuppressWarnings({"unchecked", "rawtypes"})
            Register raw = c;
            ReactiveException e = assertThrows(ReactiveException.class, () -> rx.computed(raw, () -> null),
                c.getClass().getSimpleName());
            assertTrue(e.getMessage().contains("plain Register"), e.getMessage());
        }
        Register<Integer> plain = new Register<>(0);
        assertNotNull(rx.computed(plain, () -> 1));
        clock.drain();
        assertEquals(1, plain.value());
        s.shutdown();
        clock.drain();
    }

    @Test
    void shiftedListIndexIsNotifiedOnlyWhenItsValueChanged() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        ReactiveList<String> lst = new ReactiveList<>(List.of("a", "b", "b"));
        List<List<String>> seen = List.of(new ArrayList<>(), new ArrayList<>(), new ArrayList<>());
        for (int i = 0; i < 3; i++) {
            final int idx = i;
            rx.add(() -> {
                try {
                    seen.get(idx).add(lst.get(idx));
                } catch (IndexOutOfBoundsException e) {
                    seen.get(idx).add("missing");
                }
            });
        }
        clock.drain();
        lst.removeAt(1);
        clock.drain();
        assertEquals(List.of("b"), seen.get(1), "index 1 still holds b after the shift");
        assertEquals(List.of("b", "missing"), seen.get(2));
        lst.insert(0, "a");
        clock.drain();
        assertEquals(List.of("a"), seen.get(0), "index 0 still holds a after the insert");
        assertEquals(List.of("b", "a"), seen.get(1));
        assertEquals(List.of("b", "missing", "b"), seen.get(2));
        s.shutdown();
        clock.drain();
    }

    @Test
    void countSubscribesToTheWholeCollection() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        ReactiveList<String> list = new ReactiveList<>(List.of("a"));
        ReactiveSet<String> set = new ReactiveSet<>(List.of("a"));
        ReactiveDictionary<String, Integer> dict = new ReactiveDictionary<>(Map.of("a", 1));
        ReactiveSortedSet<String> ss = new ReactiveSortedSet<>(List.of("a"));
        ReactiveSortedDictionary<String, Integer> sd = new ReactiveSortedDictionary<>(Map.of("a", 1));
        ReactiveHashedSet<String> hs = new ReactiveHashedSet<>(List.of("a"));
        ReactiveHashedDictionary<String, Integer> hd = new ReactiveHashedDictionary<>(Map.of("a", 1));
        ReactiveMultiDictionary<String, Integer> md = new ReactiveMultiDictionary<>();
        md.add("a", 1);

        Map<String, AtomicInteger> runs = new java.util.LinkedHashMap<>();
        for (String k : List.of("list", "set", "dict", "ss", "sd", "hs", "hd", "md")) {
            runs.put(k, new AtomicInteger());
        }
        rx.add(() -> { list.size(); runs.get("list").incrementAndGet(); });
        rx.add(() -> { set.size(); runs.get("set").incrementAndGet(); });
        rx.add(() -> { dict.size(); runs.get("dict").incrementAndGet(); });
        rx.add(() -> { ss.size(); runs.get("ss").incrementAndGet(); });
        rx.add(() -> { sd.size(); runs.get("sd").incrementAndGet(); });
        rx.add(() -> { hs.size(); runs.get("hs").incrementAndGet(); });
        rx.add(() -> { hd.size(); runs.get("hd").incrementAndGet(); });
        rx.add(() -> { md.keyCount(); runs.get("md").incrementAndGet(); });
        clock.drain();

        list.set(0, "b");          // same size, new picture
        dict.set("a", 2);
        sd.set("a", 2);
        hd.set("a", 2);
        md.add("a", 2);            // same key count, new picture
        set.add("a");              // no change at all
        ss.add("a");
        hs.add("a");
        clock.drain();
        for (String k : List.of("list", "dict", "sd", "hd", "md")) {
            assertEquals(2, runs.get(k).get(), k + " count reader must rerun when the picture changes");
        }
        for (String k : List.of("set", "ss", "hs")) {
            assertEquals(1, runs.get(k).get(), k + " unchanged");
        }
        s.shutdown();
        clock.drain();
    }

    @Test
    void nanKeysAndElementsUnify() {
        Double nan1 = Double.valueOf(Double.NaN);
        Double nan2 = Double.longBitsToDouble(0x7ff8000000000001L);
        assertNotSame(nan1, nan2);

        ReactiveList<Double> list = new ReactiveList<>(List.of(nan1));
        assertTrue(list.contains(nan2));
        assertFalse(list.set(0, nan2));

        ReactiveSet<Double> set = new ReactiveSet<>(List.of(nan1));
        assertTrue(set.contains(nan2));
        assertFalse(set.add(nan2));

        ReactiveHashedSet<Double> hs = new ReactiveHashedSet<>(List.of(nan1));
        assertTrue(hs.contains(nan2));
        assertFalse(hs.add(nan2));

        ReactiveSortedSet<Double> ss = new ReactiveSortedSet<>(List.of(nan1));
        assertTrue(ss.contains(nan2));
        assertFalse(ss.add(nan2));

        ReactiveDictionary<Double, String> dict = new ReactiveDictionary<>();
        dict.set(nan1, "x");
        assertTrue(dict.containsKey(nan2));
        assertFalse(dict.set(nan2, "x"));
        assertEquals(1, dict.size());

        ReactiveHashedDictionary<Double, String> hd = new ReactiveHashedDictionary<>();
        hd.set(nan1, "x");
        assertTrue(hd.containsKey(nan2));
        assertFalse(hd.set(nan2, "x"));
        assertEquals(1, hd.size());

        ReactiveSortedDictionary<Double, String> sd = new ReactiveSortedDictionary<>();
        sd.set(nan1, "x");
        assertTrue(sd.containsKey(nan2));
        assertFalse(sd.set(nan2, "x"));
        assertEquals(1, sd.size());

        ReactiveMultiDictionary<Double, Double> md = new ReactiveMultiDictionary<>();
        assertTrue(md.add(nan1, nan1));
        assertTrue(md.containsKey(nan2));
        assertTrue(md.contains(nan2, nan2));
        assertFalse(md.add(nan2, nan2));

        ReactiveQueue<Double> q = new ReactiveQueue<>();
        q.enqueue(nan1);
        assertTrue(q.contains(nan2));
    }

    @Test
    void nestedExecuteOfAlreadyPausedReactionMergesIntoItsRun() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        Register<Integer> a = new Register<>(0);
        Register<Integer> b = new Register<>(0);
        Register<Integer> c = new Register<>(0);
        AtomicInteger runs = new AtomicInteger();
        int[] stage = {0};
        AtomicReference<Reaction> ref = new AtomicReference<>();
        Reaction reaction = rx.add(() -> {
            runs.incrementAndGet();
            if (stage[0] == 0) {
                c.value();
            } else if (stage[0] == 1) {
                a.value();
                Reaction.pause(() -> {
                    stage[0] = 2;
                    s.execute(ref.get());
                    stage[0] = 1;
                });
            } else if (stage[0] == 2) {
                b.value();
            } else {
                a.value();
                b.value();
            }
        });
        ref.set(reaction);
        clock.drain();
        assertEquals(1, runs.get());
        stage[0] = 1;
        s.execute(reaction);
        assertEquals(3, runs.get());
        stage[0] = 3;
        c.setValue(1); // read only in the first run: dropped
        clock.drain();
        assertEquals(3, runs.get());
        b.setValue(1); // read by the nested run: kept
        clock.drain();
        assertEquals(4, runs.get());
        a.setValue(1);
        clock.drain();
        assertEquals(5, runs.get());
        s.shutdown();
        clock.drain();
    }

    @Test
    void staticRunAfterAndRunNotBeforeDoNothingOutsideAReaction() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler(clock);
        Reactor rx = new Reactor(s);
        AtomicInteger runs = new AtomicInteger();
        Reaction r = rx.add(runs::incrementAndGet);
        clock.drain();
        assertEquals(1, runs.get());
        assertNull(Reaction.current());
        Reaction.runAfter(10);
        Reaction.runNotBefore(10);
        clock.advance(100);
        assertEquals(1, runs.get());

        // Inside a reaction they act on that reaction.
        Register<Integer> tick = new Register<>(0);
        AtomicInteger self = new AtomicInteger();
        rx.add(() -> {
            tick.value();
            if (self.incrementAndGet() == 1) {
                Reaction.runAfter(50);
            }
        });
        clock.drain();
        assertEquals(1, self.get());
        clock.advance(50);
        assertEquals(2, self.get());
        r.trigger();
        clock.drain();
        assertEquals(2, runs.get());
        s.shutdown();
        clock.drain();
    }

    @Test
    void fakeClockFlushTerminatesWhenABatchHitsItsBudgetWithSelfRetriggeringReaction() {
        FakeClock clock = new FakeClock();
        Scheduler s = new Scheduler("loop", clock, 8.0, 16);
        Reactor rx = new Reactor(s);
        Register<Integer> reg = new Register<>(0);
        AtomicInteger runs = new AtomicInteger();
        rx.add(() -> {
            runs.incrementAndGet();
            reg.value();
            reg.setValue(reg.value() + 1);
        });
        clock.flush();
        assertEquals(16, runs.get());
        clock.flush();
        assertEquals(16, runs.get(), "after yielding, the next turn waits for a timer");
        s.shutdown();
        clock.drain();
        assertEquals(16, runs.get(), "shutdown drops the remaining self-triggered runs");
        assertTrue(s.isFinished());
    }
}
