using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Fluorine.Blazor.Tests
{
    // The test process is not a browser, so these tests give WasmScheduler a manual event loop
    // through its internal constructor. On single-threaded WebAssembly the real post is
    // ThreadPool.UnsafeQueueUserWorkItem, which the runtime runs later on the same thread.
    public class WasmSchedulerTests
    {
        [Fact]
        public void IsInstalledOnTheCallingThreadAndNeedsNoSynchronizationContext()
        {
            var loop = new ManualLoop();
            var previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            try
            {
                var scheduler = new WasmScheduler(loop.Post);
                Assert.Same(scheduler, Scheduler.Current);
                Assert.Same(scheduler, Scheduler.ForThread(Thread.CurrentThread));
                scheduler.EnsureAttached();
                var ran = false;
                scheduler.Queue(() => ran = true);
                Assert.False(ran);
                loop.Drain();
                Assert.True(ran);
                scheduler.Dispose();
                Assert.Null(Scheduler.Current);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }
        }

        [Fact]
        public void OnePostedTurnRunsOneActionInOrder()
        {
            var loop = new ManualLoop();
            var scheduler = new WasmScheduler(loop.Post);
            var order = new List<int>();
            scheduler.Queue(() =>
            {
                order.Add(1);
                scheduler.Queue(() => order.Add(3));
            });
            scheduler.Queue(() => order.Add(2));
            Assert.Empty(order);
            Assert.Equal(1, loop.Pending);
            Assert.True(loop.RunOne());
            Assert.Equal(new[] { 1 }, order);
            Assert.True(loop.RunOne());
            Assert.Equal(new[] { 1, 2 }, order);
            Assert.True(loop.RunOne());
            Assert.Equal(new[] { 1, 2, 3 }, order);
            Assert.False(loop.RunOne());
            scheduler.Dispose();
        }

        [Fact]
        public void ShutdownOnTheBrowserThreadDrainsInlineWithoutWaiting()
        {
            var loop = new ManualLoop();
            var scheduler = new WasmScheduler(loop.Post);
            var ran = 0;
            scheduler.Queue(() => ran++);
            scheduler.Queue(() => ran++);
            scheduler.Shutdown();
            Assert.Equal(2, ran);
            scheduler.Queue(() => ran++);
            loop.Drain();
            Assert.Equal(2, ran);
        }

        [Fact]
        public void AddFluorineRegistersABlazorScheduler()
        {
            var services = new ServiceCollection();
            services.AddFluorine();
            using var provider = services.BuildServiceProvider();
            using var scope = provider.CreateScope();
            var scheduler = scope.ServiceProvider.GetRequiredService<BlazorScheduler>();
            // Not a browser here, so the server scheduler. In the browser it is a WasmScheduler.
            Assert.False(OperatingSystem.IsBrowser());
            Assert.IsType<BlazorScheduler>(scheduler);
        }

        sealed class ManualLoop
        {
            readonly Queue<Action> _queue = new();

            public int Pending
            {
                get
                {
                    lock (_queue)
                        return _queue.Count;
                }
            }

            public void Post(Action callback)
            {
                lock (_queue)
                    _queue.Enqueue(callback);
            }

            public bool RunOne()
            {
                Action callback;
                lock (_queue)
                {
                    if (_queue.Count == 0)
                        return false;
                    callback = _queue.Dequeue();
                }

                callback();
                return true;
            }

            public void Drain()
            {
                while (RunOne())
                {
                }
            }
        }
    }
}
