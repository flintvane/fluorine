using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Xunit;

namespace Fluorine
{
    // The double-ended part of ReactiveQueue (spec cs 12.34-12.37): PushFront, PopBack, TryPopBack, Count, Clear.
    // The FIFO basics are in ReactiveQueueTests.cs. What each test locks in for the docs: ../ReactiveQueue-for-docs.md
    public class ReactiveQueueDequeTests
    {
        [Fact(DisplayName = "cs12.34-02 Both ends: PushFront, PopBack")]
        public void ElementsCanBeAddedAndTakenAtBothEnds()
        {
            var queue = new ReactiveQueue<string>();
            queue.PushBack("b");
            queue.PushBack("c");
            queue.PushFront("a");
            queue.PushFront(null);              // null, a, b, c

            Assert.Equal("c", queue.PopBack());
            Assert.Null(queue.PopFront());
            Assert.True(queue.TryPopBack(out var last));
            Assert.Equal("b", last);
            Assert.True(queue.TryPopFront(out var first));
            Assert.Equal("a", first);

            string missing = "sentinel";
            Assert.False(queue.TryPopBack(out missing));
            Assert.Null(missing);
            Assert.Throws<InvalidOperationException>(queue.PopBack);

            var numbers = new ReactiveQueue<int>();
            int zero = 5;
            Assert.False(numbers.TryPopBack(out zero));
            Assert.Equal(0, zero);

            numbers.PushFront(1);
            numbers.PushFront(1);
            Assert.True(numbers.TryPopBack(out zero));
            Assert.Equal(1, zero);
            Assert.Equal(1, numbers.PopFront());
        }

        [Fact(DisplayName = "cs12.34-03 Count, Clear, initial contents")]
        public void CountAndClearFollowTheContents()
        {
            var queue = new ReactiveQueue<int>(new[] { 1, 2, 3 });
            Assert.Equal(3, queue.Count);
            Assert.Equal(1, queue.PopFront());      // the first initial element is the head
            Assert.Equal(3, queue.PopBack());
            Assert.Equal(1, queue.Count);

            queue.PushBack(4);
            queue.PushFront(0);
            Assert.Equal(3, queue.Count);

            queue.Clear();
            Assert.Equal(0, queue.Count);
            Assert.False(queue.TryPopFront(out _));
            Assert.False(queue.TryPopBack(out _));

            queue.Clear();
            Assert.Equal(0, queue.Count);
            queue.PushBack(7);
            Assert.Equal(1, queue.Count);
            Assert.Equal(7, queue.PopFront());
            Assert.Equal(0, queue.Count);
        }

        [Fact(DisplayName = "cs12.35-03 PushBack, PushFront, Clear read nothing")]
        public void WritesRecordNothing()
        {
            var scheduler = new ManualScheduler();
            try
            {
                var queue = new ReactiveQueue<int>();
                var runs = 0;
                new Reactor(scheduler).Add(() =>
                {
                    runs++;
                    queue.PushBack(1);
                    queue.PushFront(2);
                    queue.Clear();
                });
                scheduler.Pump();
                Assert.Equal(1, runs);

                queue.PushBack(5);
                queue.PushFront(6);
                queue.PopBack();
                queue.PopFront();
                queue.PushBack(7);
                queue.Clear();
                scheduler.Pump();
                Assert.Equal(1, runs);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.35-04 Tail pops subscribe, also on empty")]
        public void TailPopsSubscribeAlsoWhenTheQueueIsEmpty()
        {
            var scheduler = new ManualScheduler();
            var errors = new List<Exception>();
            Action<Exception> handler = errors.Add;
            Reactive.UnhandledException += handler;
            try
            {
                var tryQueue = new ReactiveQueue<string>();
                var tryRuns = 0;
                var taken = new List<string>();
                new Reactor(scheduler).Add(() =>
                {
                    tryRuns++;
                    if (tryQueue.TryPopBack(out var item))
                        taken.Add(item);
                });

                var popQueue = new ReactiveQueue<int>();
                var popRuns = 0;
                var got = -1;
                new Reactor(scheduler).Add(() =>
                {
                    popRuns++;
                    got = popQueue.PopBack();
                });

                scheduler.Pump();
                Assert.Equal(1, tryRuns);
                Assert.Equal(1, popRuns);
                Assert.Equal(-1, got);
                Assert.IsType<InvalidOperationException>(Assert.Single(errors));

                tryQueue.PushBack("x");
                popQueue.PushBack(4);
                scheduler.Pump();
                Assert.Equal(new[] { "x" }, taken.ToArray());
                Assert.Equal(3, tryRuns);
                Assert.Equal(4, got);
                Assert.Equal(3, popRuns);
                scheduler.Pump();
                Assert.Equal(3, tryRuns);
                Assert.Equal(3, popRuns);
            }
            finally
            {
                Reactive.UnhandledException -= handler;
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.35-05 Count subscribes, also on empty")]
        public void CountSubscribesAlsoWhenTheQueueIsEmpty()
        {
            var scheduler = new ManualScheduler();
            try
            {
                var queue = new ReactiveQueue<string>();
                var seen = new List<int>();
                new Reactor(scheduler).Add(() => seen.Add(queue.Count));
                scheduler.Pump();
                Assert.Equal(new[] { 0 }, seen.ToArray());

                queue.PushBack("a");
                scheduler.Pump();
                Assert.Equal(new[] { 0, 1 }, seen.ToArray());
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.36-02 Tail pops: one per run plus an empty run")]
        public void TailPopsFollowTheSameRunCountsAsHeadPops()
        {
            var scheduler = new ManualScheduler();
            try
            {
                var onePerRun = new ReactiveQueue<int>(new[] { 1, 2, 3 });
                var oneRuns = 0;
                var oneSeen = new List<int>();
                new Reactor(scheduler).Add(() =>
                {
                    oneRuns++;
                    if (onePerRun.TryPopBack(out var item))
                        oneSeen.Add(item);
                });

                var drained = new ReactiveQueue<int>(new[] { 1, 2, 3 });
                var drainRuns = 0;
                var drainSeen = new List<int>();
                new Reactor(scheduler).Add(() =>
                {
                    drainRuns++;
                    while (drained.TryPopBack(out var item))
                        drainSeen.Add(item);
                });

                scheduler.Pump();
                Assert.Equal(new[] { 3, 2, 1 }, oneSeen.ToArray());
                Assert.Equal(4, oneRuns);
                Assert.Equal(new[] { 3, 2, 1 }, drainSeen.ToArray());
                Assert.Equal(2, drainRuns);

                scheduler.Pump();
                Assert.Equal(4, oneRuns);
                Assert.Equal(2, drainRuns);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.36-03 Adding to empty wakes either end")]
        public void AnElementAddedToAnEmptyQueueWakesAReaderAtEitherEnd()
        {
            WaitingReaderTakesWhatIsAddedToAnEmptyQueue(readAtTail: false, addAtTail: true);
            WaitingReaderTakesWhatIsAddedToAnEmptyQueue(readAtTail: false, addAtTail: false);
            WaitingReaderTakesWhatIsAddedToAnEmptyQueue(readAtTail: true, addAtTail: true);
            WaitingReaderTakesWhatIsAddedToAnEmptyQueue(readAtTail: true, addAtTail: false);
        }

        static void WaitingReaderTakesWhatIsAddedToAnEmptyQueue(bool readAtTail, bool addAtTail)
        {
            var scheduler = new ManualScheduler();
            try
            {
                var queue = new ReactiveQueue<int>();
                var runs = 0;
                var seen = new List<int>();
                new Reactor(scheduler).Add(() =>
                {
                    runs++;
                    var taken = readAtTail ? queue.TryPopBack(out var item) : queue.TryPopFront(out item);
                    if (taken)
                        seen.Add(item);
                });
                scheduler.Pump();
                Assert.Equal(1, runs);

                if (addAtTail)
                    queue.PushBack(9);
                else
                    queue.PushFront(9);
                scheduler.Pump();
                Assert.Equal(new[] { 9 }, seen.ToArray());
                Assert.Equal(3, runs);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.36-04 Count triggers on each size change")]
        public void EveryChangeOfTheSizeTriggersCount()
        {
            var scheduler = new ManualScheduler();
            try
            {
                var queue = new ReactiveQueue<int>();
                var runs = 0;
                var seen = new List<int>();
                new Reactor(scheduler).Add(() =>
                {
                    runs++;
                    seen.Add(queue.Count);
                });
                scheduler.Pump();

                void Step(Action write, int expectedCount)
                {
                    var before = runs;
                    write();
                    scheduler.Pump();
                    Assert.Equal(before + 1, runs);
                    Assert.Equal(expectedCount, seen[seen.Count - 1]);
                }

                Step(() => queue.PushBack(1), 1);
                Step(() => queue.PushFront(2), 2);
                Step(() => queue.PushBack(3), 3);
                Step(() => queue.PopFront(), 2);
                Step(() => queue.PopBack(), 1);
                Step(() => queue.TryPopFront(out _), 0);
                Step(() => queue.PushFront(4), 1);
                Step(() => queue.TryPopBack(out _), 0);
                queue.PushBack(5);
                queue.PushBack(6);
                scheduler.Pump();
                Step(() => queue.Clear(), 0);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.36-05 Empty Clear, failed pops: no trigger")]
        public void ClearOnAnEmptyQueueAndFailedPopsTriggerNothing()
        {
            var scheduler = new ManualScheduler();
            try
            {
                var queue = new ReactiveQueue<int>();
                var headRuns = 0;
                var tailRuns = 0;
                var countRuns = 0;
                new Reactor(scheduler).Add(() => { headRuns++; queue.TryPopFront(out _); });
                new Reactor(scheduler).Add(() => { tailRuns++; queue.TryPopBack(out _); });
                new Reactor(scheduler).Add(() => { countRuns++; _ = queue.Count; });
                scheduler.Pump();
                Assert.Equal((1, 1, 1), (headRuns, tailRuns, countRuns));

                queue.Clear();
                Assert.False(queue.TryPopFront(out _));
                Assert.False(queue.TryPopBack(out _));
                scheduler.Pump();
                Assert.Equal((1, 1, 1), (headRuns, tailRuns, countRuns));

                var failingRuns = 0;
                new Reactor(scheduler).Add(() =>
                {
                    failingRuns++;
                    queue.TryPopFront(out _);
                    queue.TryPopBack(out _);
                });
                scheduler.Pump();
                Assert.Equal(1, failingRuns);
                Assert.Equal((1, 1, 1), (headRuns, tailRuns, countRuns));
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.37-04 PopBack outside a reaction")]
        public void OutsidePopBackTakesTheTailTheReactionNeverSees()
        {
            var scheduler = new ManualScheduler();
            try
            {
                var queue = new ReactiveQueue<string>(new[] { "a", "b", "c" });
                var runs = 0;
                var seen = new List<string>();
                new Reactor(scheduler).Add(() =>
                {
                    runs++;
                    if (queue.TryPopFront(out var item))
                        seen.Add(item);
                });
                Assert.Equal("c", queue.PopBack());

                scheduler.Pump();
                Assert.Equal(new[] { "a", "b" }, seen.ToArray());
                Assert.Equal(3, runs);
                scheduler.Pump();
                Assert.Equal(3, runs);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.37-05 Both ends: each element once")]
        public void ReactionsAtBothEndsShareTheElements()
        {
            var scheduler = new ManualScheduler();
            try
            {
                var queue = new ReactiveQueue<int>(Enumerable.Range(0, 6));
                var fromFront = new List<int>();
                var fromBack = new List<int>();
                new Reactor(scheduler).Add(() =>
                {
                    if (queue.TryPopFront(out var item))
                        fromFront.Add(item);
                });
                new Reactor(scheduler).Add(() =>
                {
                    if (queue.TryPopBack(out var item))
                        fromBack.Add(item);
                });
                scheduler.Pump();

                Assert.Equal(Enumerable.Range(0, 6), fromFront.Concat(fromBack).OrderBy(item => item));
                Assert.Equal(fromFront.OrderBy(item => item), fromFront);
                Assert.Equal(fromBack.OrderByDescending(item => item), fromBack);
                scheduler.Pump();
                Assert.Equal(6, fromFront.Count + fromBack.Count);
                Assert.Equal(0, queue.Count);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.37-06 Threaded producers, both ends: once")]
        public void ReactionsAtBothEndsOnTwoThreadsTakeEveryElementOnce()
        {
            using var frontHost = new ThreadHost();
            using var backHost = new ThreadHost();
            const int producers = 4;
            const int each = 500;
            const int total = producers * each;
            var queue = new ReactiveQueue<int>();
            var got = new List<int>();
            var taken = 0;
            var done = new ManualResetEventSlim(false);

            void Take(int item)
            {
                lock (got)
                    got.Add(item);
                if (Interlocked.Increment(ref taken) == total)
                    done.Set();
            }

            frontHost.NewReactor().Add(() =>
            {
                while (queue.TryPopFront(out var item))
                    Take(item);
            });
            backHost.NewReactor().Add(() =>
            {
                while (queue.TryPopBack(out var item))
                    Take(item);
            });

            var threads = new Thread[producers];
            var error = new Exception[1];
            for (var p = 0; p < producers; p++)
            {
                var id = p;
                threads[p] = new Thread(() =>
                {
                    try
                    {
                        for (var i = 0; i < each; i++)
                        {
                            if (id % 2 == 0)
                                queue.PushBack(id * each + i);
                            else
                                queue.PushFront(id * each + i);
                        }
                    }
                    catch (Exception ex)
                    {
                        Interlocked.CompareExchange(ref error[0], ex, null);
                    }
                });
                threads[p].Start();
            }

            foreach (var thread in threads)
                thread.Join();
            if (error[0] != null)
                throw new Exception("Producer failed.", error[0]);
            done.Wait();

            Assert.Equal(Enumerable.Range(0, total), got.OrderBy(item => item));
        }

        [Fact(DisplayName = "cs12.37-07 Threads popping both ends: once")]
        public void ThreadsPoppingFromBothEndsTakeEveryElementOnce()
        {
            const int total = 20000;
            const int poppers = 4;
            var queue = new ReactiveQueue<int>(Enumerable.Range(0, total));
            var go = new ManualResetEventSlim(false);
            var results = new List<int>[poppers];
            var threads = new Thread[poppers];
            var error = new Exception[1];
            for (var t = 0; t < poppers; t++)
            {
                var mine = results[t] = new List<int>();
                var fromBack = t % 2 == 1;
                threads[t] = new Thread(() =>
                {
                    try
                    {
                        go.Wait();
                        int item;
                        while (fromBack ? queue.TryPopBack(out item) : queue.TryPopFront(out item))
                            mine.Add(item);
                    }
                    catch (Exception ex)
                    {
                        Interlocked.CompareExchange(ref error[0], ex, null);
                    }
                });
                threads[t].Start();
            }

            go.Set();
            foreach (var thread in threads)
                thread.Join();
            if (error[0] != null)
                throw new Exception("Popper failed.", error[0]);

            Assert.Equal(Enumerable.Range(0, total), results.SelectMany(list => list).OrderBy(item => item));
            Assert.Equal(0, queue.Count);
        }
    }
}
