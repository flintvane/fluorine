using System.Collections.Generic;
using System.Threading;
using System;
using Xunit;

namespace Fluorine;

public abstract class SemanticsAcceptanceTest : AcceptanceTest
{
    protected static void NotePeak(ref int peak, int now)
    {
        int prev;
        do
        {
            prev = Volatile.Read(ref peak);
            if (now <= prev)
                return;
        }
        while (Interlocked.CompareExchange(ref peak, now, prev) != prev);
    }

    protected static Thread[] StartThreads(int count, Action body)
    {
        var threads = new Thread[count];
        for (var i = 0; i < count; i++)
        {
            threads[i] = new Thread(() => body())
            {
                IsBackground = true
            };
            threads[i].Start();
        }
        return threads;
    }

    protected static void JoinAll(Thread[] threads)
    {
        for (var i = 0; i < threads.Length; i++)
            Assert.True(threads[i].Join(Harness.TimeoutMs), "worker timed out");
    }

    protected static string[] Snapshot(List<string> items)
    {
        lock (items)
            return [.. items];
    }

    protected static string Last(List<string> items)
    {
        lock (items)
            return items[items.Count - 1];
    }

    protected sealed class ReenterEqual
    {
        public Register<ReenterEqual> Reg;
        public int Id;

        public override bool Equals(object obj)
        {
            if (ReferenceEquals(this, obj))
                return true;
            var done = new ManualResetEvent(false);
            Exception error = null;
            var thread = new Thread(() =>
            {
                try
                {
                    if (Reg != null)
                    {
                        Reg.RecordRead();
                        Reg.TriggerReactions();
                    }
                }
                catch (Exception ex)
                {
                    error = ex;
                }
                finally
                {
                    done.Set();
                }
            })
            {
                IsBackground = true
            };
            thread.Start();
            if (!done.WaitOne(Harness.TimeoutMs))
                throw new TimeoutException("equality re-entered the register and deadlocked");
            thread.Join();
            if (error != null)
                throw new InvalidOperationException("re-entrant register call failed", error);
            var other = obj as ReenterEqual;
            return other != null && other.Id == Id;
        }

        public override int GetHashCode()
        {
            return Id;
        }
    }
}