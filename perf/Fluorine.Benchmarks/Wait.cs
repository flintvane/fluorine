using System.Diagnostics;
using System.Reflection;
using Fluorine;

namespace Fluorine.Benchmarks;

/// <summary>Cross-thread run counter. The reaction calls <see cref="Bump"/>; the benchmark waits on <see cref="Count"/>.</summary>
sealed class Runs
{
    public int Count;

    public int Read() => Volatile.Read(ref Count);

    public void Bump() => Interlocked.Increment(ref Count);
}

/// <summary>Consumed by reactions so a release build cannot delete the reads and writes under test.</summary>
static class Sink
{
    public static volatile int Last;
}

static class Faults
{
    static int _count;

    public static string Last { get; private set; } = "";

    public static int Count => Volatile.Read(ref _count);

    public static void Hook()
    {
        Reactive.UnhandledException += ex =>
        {
            Interlocked.Increment(ref _count);
            Last = ex.GetType().Name + ": " + ex.Message;
        };
    }
}

class BenchmarkFailedException : Exception
{
    public BenchmarkFailedException(string message) : base(message)
    {
    }
}

sealed class BenchmarkTimeoutException : BenchmarkFailedException
{
    public BenchmarkTimeoutException(string message) : base(message)
    {
    }
}

static class Wait
{
    public const int TimeoutMs = 30_000;

    public static void Until(ref int counter, int target, string what)
    {
        int faults = Faults.Count;
        long start = Stopwatch.GetTimestamp();

        // Busy-spin first. A queued item on ThreadScheduler finishes in a few microseconds, and the
        // default SpinOnce() eventually calls Thread.Sleep(1). On the coarse Windows timer that sleep
        // lasts about 10 ms and would replace the hand-off in the measurement.
        for (int i = 0; i < 256; i++)
        {
            if (Reached(ref counter, target, what))
                return;
            Thread.SpinWait(1 << Math.Min(i, 8));
        }

        var spin = new SpinWait();
        while (true)
        {
            if (Reached(ref counter, target, what))
                return;

            // -1 never calls Thread.Sleep(1). Yield and Sleep(0) still run once the spin count is high,
            // so a slow UI pump does not peg a core until the timeout.
            spin.SpinOnce(-1);
            if ((spin.Count & 255) != 0)
                continue;

            double ms = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
            if (ms <= TimeoutMs)
                continue;

            string extra = Faults.Count != faults ? "; unhandled exception: " + Faults.Last : "";
            throw new BenchmarkTimeoutException(
                $"{what}: timed out with {Volatile.Read(ref counter)} of {target} runs{extra}");
        }
    }

    static bool Reached(ref int counter, int target, string what)
    {
        int now = Volatile.Read(ref counter);
        if (now < target)
            return false;
        if (now != target)
            throw new BenchmarkFailedException($"{what}: run count {now}, expected exactly {target}");
        return true;
    }

    public static Exception Unwrap(Exception ex) =>
        ex is TargetInvocationException tie && tie.InnerException != null
            ? Unwrap(tie.InnerException)
            : ex;
}
