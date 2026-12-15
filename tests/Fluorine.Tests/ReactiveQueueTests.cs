using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Xunit;

namespace Fluorine
{
    // What each test locks in for the docs: ../ReactiveQueue-for-docs.md
    public class ReactiveQueueTests
    {
        [Fact(DisplayName = "cs12.34-01 Queue is FIFO, incl. duplicates/null")]
        public void PushPopAndTryPopAreFifo()
        {
            var queue = new ReactiveQueue<string>();
            var same = new Same();
            queue.PushBack("a");
            queue.PushBack(null);
            queue.PushBack("a");

            Assert.Equal("a", queue.PopFront());
            Assert.Null(queue.PopFront());
            Assert.Equal("a", queue.PopFront());
            var empty = Assert.Throws<InvalidOperationException>(queue.PopFront);
            Assert.Equal("The queue is empty.", empty.Message);

            string missing = "sentinel";
            Assert.False(queue.TryPopFront(out missing));
            Assert.Null(missing);

            var numbers = new ReactiveQueue<int>();
            int zero = 5;
            Assert.False(numbers.TryPopFront(out zero));
            Assert.Equal(0, zero);
            numbers.PushBack(0);
            Assert.True(numbers.TryPopFront(out zero));
            Assert.Equal(0, zero);

            var instances = new ReactiveQueue<Same>();
            instances.PushBack(same);
            instances.PushBack(same);
            Assert.Same(same, instances.PopFront());
            Assert.Same(same, instances.PopFront());
        }

        [Fact]
        public void ConstructorStoresTheSequenceAndRejectsNull()
        {
            var queue = new ReactiveQueue<string>(new[] { "a", null, "a" });
            Assert.Equal("a", queue.PopFront());
            Assert.Null(queue.PopFront());
            Assert.Equal("a", queue.PopFront());
            Assert.False(queue.TryPopFront(out _));

            var empty = new ReactiveQueue<int>(new int[0]);
            Assert.False(empty.TryPopFront(out _));
            Assert.Throws<ArgumentNullException>(() => new ReactiveQueue<int>(null));
        }

        [Fact]
        public void ThereIsNoPicture()
        {
            var type = typeof(ReactiveQueue<int>);
            Assert.True(typeof(Register).IsAssignableFrom(type));
            Assert.False(type.BaseType.IsGenericType);
            Assert.Null(type.GetProperty("Value"));
            Assert.Null(type.GetNestedType("Version"));
            Assert.False(typeof(System.Collections.IEnumerable).IsAssignableFrom(type));
        }

        [Fact]
        public void EqualityIsNotConsulted()
        {
            var queue = new ReactiveQueue<Boom>();
            var item = new Boom();
            queue.PushBack(item);
            queue.PushBack(item);
            Assert.Same(item, queue.PopFront());
            Assert.Same(item, queue.PopFront());
        }

        [Fact]
        public void AnEqualElementIsStillANewHead()
        {
            var scheduler = new ManualScheduler();
            try
            {
                var queue = new ReactiveQueue<int>();
                var seen = new List<int>();
                new Reactor(scheduler).Add(() =>
                {
                    if (queue.TryPopFront(out var item))
                        seen.Add(item);
                });
                scheduler.Pump();
                Assert.Empty(seen);

                queue.PushBack(1);
                scheduler.Pump();
                Assert.Equal(new[] { 1 }, seen.ToArray());
                queue.PushBack(1);
                scheduler.Pump();
                Assert.Equal(new[] { 1, 1 }, seen.ToArray());
                scheduler.Pump();
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.35-01 Empty TryPopFront subscribes; push reruns")]
        public void WaitingTryPopRerunsWhenPushMakesAHead()
        {
            var scheduler = new ManualScheduler();
            try
            {
                var queue = new ReactiveQueue<string>();
                var runs = 0;
                var found = false;
                string seen = "no";
                new Reactor(scheduler).Add(() =>
                {
                    runs++;
                    var popped=queue.TryPopFront(out var seentm);
                    found |= popped;
                    if(popped) seen=seentm;
                });
                scheduler.Pump();
                Assert.Equal(1, runs);
                Assert.False(found);
                Assert.Equal("no",seen);

                queue.PushBack(null);
                scheduler.Pump();
                Assert.Equal(3, runs);
                Assert.True(found);
                Assert.Null(seen);
                scheduler.Pump();
                Assert.Equal(3, runs);

                queue.PushBack("b");
                scheduler.Pump();
                Assert.Equal(5, runs);
                Assert.Equal("b", seen);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.36-01 Every pop triggers, also the last")]
        public void StopWhenEmptyWasTriggered()
        {
            var scheduler = new ManualScheduler();
            try
            {
                var queue = new ReactiveQueue<int>(new[] { 1, 2, 3 });
                var runs = 0;
                var seen = new List<int>();
                new Reactor(scheduler).Add(() =>
                {
                    runs++;
                    if (queue.TryPopFront(out var item))
                        seen.Add(item);
                });
                scheduler.Pump();
                Assert.Equal(new[] { 1, 2, 3 }, seen.ToArray());
                Assert.Equal(4, runs);
                scheduler.Pump();
                Assert.Equal(4, runs);
                Assert.False(queue.TryPopFront(out _));
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact]
        public void DrainLoopFollowsUpOnceWhenAPopUncoversTheNextHead()
        {
            var scheduler = new ManualScheduler();
            try
            {
                var queue = new ReactiveQueue<int>(new[] { 1, 2, 3 });
                var runs = 0;
                var seen = new List<int>();
                new Reactor(scheduler).Add(() =>
                {
                    runs++;
                    while (queue.TryPopFront(out var item))
                        seen.Add(item);
                });
                scheduler.Pump();
                Assert.Equal(new[] { 1, 2, 3 }, seen.ToArray());
                Assert.Equal(2, runs);
                scheduler.Pump();
                Assert.Equal(2, runs);

                queue.PushBack(4);
                queue.PushBack(5);
                scheduler.Pump();
                Assert.Equal(new[] { 1, 2, 3, 4, 5 }, seen.ToArray());
                Assert.Equal(4, runs);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact]
        public void PopInSameReactionStillTriggers()
        {
            var scheduler = new ManualScheduler();
            try
            {
                var queue = new ReactiveQueue<string>();
                var runs = 0;
                new Reactor(scheduler).Add(() =>
                {
                    runs++;
                    if (runs == 1)
                    {
                        queue.PushBack("a");
                        Assert.True(queue.TryPopFront(out var item));
                        Assert.Equal("a", item);
                    }
                });
                scheduler.Pump();
                Assert.Equal(2, runs);
                // scheduler.Pump();
                // Assert.Equal(1, runs);
                Assert.False(queue.TryPopFront(out _));
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact]
        public void PausedPopConsumesAndDoesNotSubscribe()
        {
            var scheduler = new ManualScheduler();
            try
            {
                var queue = new ReactiveQueue<string>();
                queue.PushBack("hidden");
                var runs = 0;
                string paused = null;
                new Reactor(scheduler).Add(() =>
                {
                    runs++;
                    Reaction.Pause(() => queue.TryPopFront(out paused));
                });
                scheduler.Pump();
                Assert.Equal(1, runs);
                Assert.Equal("hidden", paused);

                queue.PushBack("later");
                scheduler.Pump();
                Assert.Equal(1, runs);
                Assert.Equal("later", queue.PopFront());
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact]
        public void SkippingPopDropsTheHeadWatch()
        {
            var scheduler = new ManualScheduler();
            try
            {
                var queue = new ReactiveQueue<string>();
                var runs = 0;
                var watch = true;
                var seen = new List<string>();
                new Reactor(scheduler).Add(() =>
                {
                    runs++;
                    if (!watch)
                        return;
                    if (queue.TryPopFront(out var item))
                        seen.Add(item);
                });
                scheduler.Pump();
                Assert.Equal(1, runs);

                queue.PushBack("a");
                queue.PushBack("b");
                watch = false;
                scheduler.Pump();
                Assert.Equal(2, runs);
                Assert.Empty(seen);

                queue.PushBack("c");
                scheduler.Pump();
                Assert.Equal(2, runs);
                Assert.Equal("a", queue.PopFront());
                Assert.Equal("b", queue.PopFront());
                Assert.Equal("c", queue.PopFront());
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact]
        public void DisposingTheReactionDropsTheHeadWatch()
        {
            var scheduler = new ManualScheduler();
            try
            {
                var queue = new ReactiveQueue<string>();
                var runs = 0;
                var reaction = new Reactor(scheduler).Add(() =>
                {
                    runs++;
                    queue.TryPopFront(out _);
                });
                scheduler.Pump();
                Assert.Equal(1, runs);
                var afterDispose = reaction.ExecutionCount;
                reaction.Dispose();
                scheduler.Pump();
                Assert.Equal(1, runs);
                Assert.True(reaction.ExecutionCount > afterDispose);
                var settled = reaction.ExecutionCount;

                queue.PushBack("z");
                scheduler.Pump();
                Assert.Equal(1, runs);
                Assert.Equal(settled, reaction.ExecutionCount);
                Assert.Equal("z", queue.PopFront());
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.35-02 PopFront on empty subscribes, then throws")]
        public void PopOnEmptySubscribesThenThrows()
        {
            var scheduler = new ManualScheduler();
            var errors = new List<Exception>();
            Action<Exception> handler = errors.Add;
            Reactive.UnhandledException += handler;
            try
            {
                var queue = new ReactiveQueue<int>();
                var runs = 0;
                var got = -1;
                new Reactor(scheduler).Add(() =>
                {
                    runs++;
                    got = queue.PopFront();
                });
                scheduler.Pump();
                Assert.Equal(1, runs);
                Assert.Equal(-1, got);
                var error = Assert.Single(errors);
                Assert.IsType<InvalidOperationException>(error);
                Assert.Equal("The queue is empty.", error.Message);

                queue.PushBack(4);
                scheduler.Pump();
                Assert.Equal(3, runs);
                Assert.Equal(4, got);
                Assert.Equal(2,errors.Count);
                scheduler.Pump();
                Assert.Equal(3, runs);
            }
            finally
            {
                Reactive.UnhandledException -= handler;
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.37-01 PopFront outside reaction takes the head")]
        public void OutsidePopRemovesTheHeadTheReactionWouldHaveTaken()
        {
            var scheduler = new ManualScheduler();
            try
            {
                var queue = new ReactiveQueue<string>();
                queue.PushBack("a");
                queue.PushBack("b");
                Assert.Equal("a", queue.PopFront());

                var runs = 0;
                var seen = new List<string>();
                new Reactor(scheduler).Add(() =>
                {
                    runs++;
                    if (queue.TryPopFront(out var item))
                        seen.Add(item);
                });
                scheduler.Pump();
                Assert.Equal(new[] { "b" }, seen.ToArray());
                Assert.Equal(2, runs);
                scheduler.Pump();
                Assert.Equal(2, runs);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.37-02 Two consumers: each item handled once")]
        public void CompetingPopsShareTheItems()
        {
            var scheduler = new ManualScheduler();
            try
            {
                var queue = new ReactiveQueue<int>();
                var first = new List<int>();
                var second = new List<int>();
                new Reactor(scheduler).Add(() =>
                {
                    if (queue.TryPopFront(out var item))
                        first.Add(item);
                });
                new Reactor(scheduler).Add(() =>
                {
                    if (queue.TryPopFront(out var item))
                        second.Add(item);
                });
                scheduler.Pump();
                for (var i = 0; i < 6; i++)
                    queue.PushBack(i);
                scheduler.Pump();

                var taken = first.Concat(second).OrderBy(item => item).ToArray();
                Assert.Equal(Enumerable.Range(0, 6), taken);
                Assert.Equal(taken.Length, first.Concat(second).Distinct().Count());
                scheduler.Pump();
                Assert.Equal(6, first.Count + second.Count);
            }
            finally
            {
                scheduler.Shutdown();
            }
        }

        [Fact(DisplayName = "cs12.37-03 Threaded producers: none lost, in order")]
        public void AReactionKeepsUpWithProducersOnOtherThreads()
        {
            using var host = new ThreadHost();
            const int producers = 4;
            const int each = 200;
            var total = producers * each;
            var queue = new ReactiveQueue<int>();
            var got = new List<int>();
            var done = new ManualResetEventSlim(false);
            host.NewReactor().Add(() =>
            {
                while (queue.TryPopFront(out var item))
                {
                    got.Add(item);
                    if (got.Count == total)
                        done.Set();
                }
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
                        var start = id * each;
                        for (var i = 0; i < each; i++)
                            queue.PushBack(start + i);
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
            WaitUntil.Event(done, "queue consumer");

            Assert.Equal(total, got.Count);
            Assert.Equal(total, got.Distinct().Count());
            for (var p = 0; p < producers; p++)
            {
                var slice = got.Where(item => item / each == p).ToArray();
                Assert.Equal(Enumerable.Range(p * each, each), slice);
            }
        }

        [Fact]
        public void ConcurrentPushAndPopDoesNotTearAStruct()
        {
            const int producers = 4;
            const int each = 2500;
            var total = producers * each;
            var queue = new ReactiveQueue<Box>();
            var threads = new Thread[producers];
            var error = new Exception[1];
            for (var p = 0; p < producers; p++)
            {
                var id = p;
                threads[p] = new Thread(() =>
                {
                    try
                    {
                        var start = id * each;
                        for (var i = 0; i < each; i++)
                            queue.PushBack(new Box(start + i));
                    }
                    catch (Exception ex)
                    {
                        Interlocked.CompareExchange(ref error[0], ex, null);
                    }
                });
                threads[p].Start();
            }

            var got = new List<long>(total);
            var started = Stopwatch.StartNew();
            while (got.Count < total)
            {
                if (queue.TryPopFront(out var box))
                {
                    if (box.A != box.B || box.B != box.C || box.C != box.D)
                        throw new InvalidOperationException("Torn queue element " + box.A);
                    got.Add(box.A);
                    continue;
                }

                if (error[0] != null)
                    throw new Exception("Producer failed.", error[0]);
                if (started.Elapsed > TimeSpan.FromSeconds(15))
                    throw new TimeoutException("struct pop");
                Thread.Sleep(0);
            }

            foreach (var thread in threads)
                thread.Join();
            Assert.Equal(total, got.Distinct().Count());
            for (var p = 0; p < producers; p++)
            {
                var slice = got.Where(item => item / each == p).ToArray();
                Assert.Equal(Enumerable.Range(p * each, each).Select(item => (long)item), slice);
            }
        }

        struct Box(long value)
        {
            public long A = value;
            public long B = value;
            public long C = value;
            public long D = value;
        }

        sealed class Same
        {
        }

        sealed class Boom
        {
            public override bool Equals(object obj) => throw new InvalidOperationException("equals");
            public override int GetHashCode() => throw new InvalidOperationException("hash");
        }
    }
}
