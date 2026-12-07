using System;
using System.Threading;

namespace Fluorine
{
    /// <summary>
    /// The <see cref="BlazorScheduler"/> for single-threaded WebAssembly, where there is no
    /// <see cref="SynchronizationContext"/>. It is bound to the one browser thread and wakes that thread's
    /// event loop through the thread pool.
    /// </summary>
    /// <remarks>
    /// <para><see cref="FluorineServiceCollectionExtensions.AddFluorine"/> registers this type as the
    /// <see cref="BlazorScheduler"/> when <see cref="OperatingSystem.IsBrowser"/> is true, so a WebAssembly
    /// app needs no extra glue. Components keep injecting <see cref="BlazorScheduler"/>.</para>
    /// <para>Single-threaded WebAssembly has one thread, the browser's. The constructor installs this scheduler
    /// on it, so <see cref="Scheduler.Current"/> returns it and it is the owner thread
    /// there, as for <c>WinFormsScheduler</c> on the UI thread. <see cref="BlazorScheduler.EnsureAttached"/> therefore needs no
    /// synchronisation context and does nothing.</para>
    /// <para>The wake-up differs from a UI loop. On single-threaded WebAssembly (net8 and net10)
    /// <see cref="ThreadPool.QueueUserWorkItem(WaitCallback)"/> hands the work to the runtime, which schedules
    /// it with <c>setTimeout(0)</c>. It runs later, on the same thread, after the current JavaScript task, so
    /// the browser can render in between. One posted turn runs one queued item. The scheduler never blocks;
    /// <see cref="Scheduler.Shutdown"/> on the browser thread drains the queue inline.</para>
    /// <para>With WebAssembly threads enabled, thread-pool work may run on a worker thread. This scheduler is
    /// for the single-threaded runtime.</para>
    /// </remarks>
    public sealed class WasmScheduler : BlazorScheduler
    {
        /// <summary>
        /// Creates the scheduler and installs it on the calling thread, the browser thread.
        /// </summary>
        /// <exception cref="ReactiveException">The calling thread already has another scheduler.</exception>
        public WasmScheduler() : this(PostToBrowserEventLoop)
        {
        }

        // Tests supply their own post, because OperatingSystem.IsBrowser() is false in the test process.
        internal WasmScheduler(Action<Action> post)
        {
            InstallOnCurrentThread();
            AttachToLoop(post);
        }

        static void PostToBrowserEventLoop(Action callback)
        {
            // Unsafe: the caller's ExecutionContext (and so an ambient scheduler) does not flow into the turn.
            ThreadPool.UnsafeQueueUserWorkItem(static state => ((Action)state)(), callback);
        }
    }
}
