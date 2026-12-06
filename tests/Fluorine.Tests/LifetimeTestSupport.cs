using System;
using System.Threading;
using Xunit;

namespace Fluorine
{
    /// <summary>
    /// A test that depends on the garbage collector reclaiming (or not reclaiming) an object.
    /// It runs in Debug builds only and is reported as skipped in Release builds, because the
    /// Release JIT may keep an unreachable object alive and its GC is hard to steer (Werner 2026-12-06).
    /// Use it for every test that asserts on a <see cref="WeakReference"/>.
    /// </summary>
    public sealed class DebugOnlyFactAttribute : FactAttribute
    {
        public DebugOnlyFactAttribute()
        {
#if !DEBUG
            Skip = "GC test: runs in Debug builds only (the Release GC is hard to steer).";
#endif
        }
    }

    static class GcHelper
    {
        // Same pattern as Rule_12_15_01: the object was allocated in a [MethodImpl(NoInlining)] helper,
        // so no local, closure or lambda of the test method still refers to it.
        public static void Collect()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        // For an object that another thread may still be unwinding a frame of: collect until it is gone.
        // This waits for the collection to succeed; it passes as soon as the object is gone and only
        // goes on waiting (WaitUntil's failsafe) when something really keeps the object reachable.
        public static void WaitUntilCollected(WeakReference target, string name)
        {
            WaitUntil.True(() =>
            {
                Collect();
                return !target.IsAlive;
            }, name);
        }
    }

    /// <summary>Counts how often a reaction lambda ran. The lambda captures this, never its own reactor.</summary>
    sealed class RunCounter
    {
        int _runs;

        public int N => Volatile.Read(ref _runs);

        public void Hit() => Interlocked.Increment(ref _runs);
    }
}
