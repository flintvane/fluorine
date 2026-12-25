using System;
using System.Collections.Concurrent;

namespace Fluorine;

static class SkipLog
{
    public static readonly ConcurrentBag<string> Entries = [];

    public static void CouldNotRun(string test, string reason)
    {
        var line = test + ": " + reason;
        Entries.Add(line);
        Console.WriteLine("COULD NOT RUN " + line);
    }
}