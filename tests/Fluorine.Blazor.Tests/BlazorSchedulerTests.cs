using System;
using System.Collections.Generic;
using System.Threading;
using Xunit;

namespace Fluorine.Blazor.Tests
{
    public class BlazorSchedulerTests
    {
        [Fact]
        public void ServerAttachDoesNotPinTheThread()
        {
            using (var ctx = new QueueContext())
            {
                var scheduler = new BlazorScheduler(ctx);
                Assert.Null(Scheduler.Current);
                Assert.Null(Scheduler.ForThread(Thread.CurrentThread));
                using (scheduler.Enter())
                    Assert.Same(scheduler, Scheduler.Current);
                Assert.Null(Scheduler.Current);
                scheduler.Dispose();
            }
        }

        [Fact]
        public void QueueDoesNotRunInlineAndRunsOnTheContext()
        {
            using (var ctx = new QueueContext())
            {
                var scheduler = new BlazorScheduler(ctx);
                Scheduler seen = null;
                var ranOn = 0;
                var ran = false;
                scheduler.Queue(() =>
                {
                    ran = true;
                    ranOn = Thread.CurrentThread.ManagedThreadId;
                    seen = Scheduler.Current;
                });
                Assert.False(ran);
                ctx.Drain();
                Assert.True(ran);
                Assert.Same(scheduler, seen);
                Assert.Equal(Thread.CurrentThread.ManagedThreadId, ranOn);
                Assert.Null(Scheduler.Current);
                scheduler.Dispose();
            }
        }

        [Fact]
        public void ShutdownOnTheContextDrainsWithoutWaitingForAnotherTurn()
        {
            using (var ctx = new QueueContext())
            {
                var scheduler = new BlazorScheduler(ctx);
                var ran = false;
                scheduler.Queue(() => ran = true);
                scheduler.Shutdown();
                Assert.True(ran);
                var after = false;
                scheduler.Queue(() => after = true);
                ctx.Drain();
                Assert.False(after);
            }
        }

        [Fact]
        public void DisposeFromAQueuedActionCompletes()
        {
            using (var ctx = new QueueContext())
            {
                var scheduler = new BlazorScheduler(ctx);
                scheduler.Queue(() => scheduler.Dispose());
                ctx.Drain();
                var after = false;
                scheduler.Queue(() => after = true);
                ctx.Drain();
                Assert.False(after);
            }
        }

        [Fact]
        public void OneTurnRunsOneAction()
        {
            using (var ctx = new QueueContext())
            {
                var scheduler = new BlazorScheduler(ctx);
                var order = new List<int>();
                scheduler.Queue(() =>
                {
                    order.Add(1);
                    scheduler.Queue(() => order.Add(2));
                });
                // The first post is already queued on the context. Running it must not
                // also run the action it queues: that one waits for the next turn.
                var ran = ctx.RunOne();
                Assert.True(ran);
                Assert.Equal(new[] { 1 }, order);
                Assert.True(ctx.RunOne());
                Assert.Equal(new[] { 1, 2 }, order);
                scheduler.Dispose();
            }
        }

        sealed class QueueContext : SynchronizationContext, IDisposable
        {
            readonly Queue<Tuple<SendOrPostCallback, object>> _queue = new();

            public QueueContext()
            {
                SetSynchronizationContext(this);
            }

            public int Pending
            {
                get
                {
                    lock (_queue)
                        return _queue.Count;
                }
            }

            public override void Post(SendOrPostCallback d, object state)
            {
                lock (_queue)
                    _queue.Enqueue(Tuple.Create(d, state));
            }

            public bool RunOne()
            {
                Tuple<SendOrPostCallback, object> item = null;
                lock (_queue)
                {
                    if (_queue.Count == 0)
                        return false;
                    item = _queue.Dequeue();
                }

                var previous = Current;
                SetSynchronizationContext(this);
                try
                {
                    item.Item1(item.Item2);
                }
                finally
                {
                    SetSynchronizationContext(previous);
                }

                return true;
            }

            public void Drain()
            {
                while (RunOne())
                {
                }
            }

            public void Dispose()
            {
                if (Current == this)
                    SetSynchronizationContext(null);
            }
        }
    }
}
