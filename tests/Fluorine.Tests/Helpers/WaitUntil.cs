using System;
using System.Diagnostics;
using System.Threading;

namespace Fluorine;

static class WaitUntil
{
    public static void True(Func<bool> condition, string name)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.Elapsed > TimeSpan.FromSeconds(15))
                throw new TimeoutException(name);
            Thread.Sleep(5);
        }
    }

    public static void Event(ManualResetEventSlim evt, string name)
    {
        if (!evt.Wait(TimeSpan.FromSeconds(15)))
            throw new TimeoutException(name);
    }
}