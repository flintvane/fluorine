using System.Collections.Concurrent;
using System.Reflection;
using Fluorine;

namespace Fluorine.Benchmarks;

/// <summary>
/// One live scheduler. The suite creates a single host at a time and shuts it down, waiting until the
/// shutdown has finished, before the next host. PooledScheduler and PuddleScheduler share that one-instance rule.
/// </summary>
sealed class SchedulerHost : IDisposable
{
    readonly Action _shutdownExtra;

    SchedulerHost(string key, string name, Scheduler scheduler, bool singleThread, Action shutdownExtra)
    {
        Key = key;
        Name = name;
        Scheduler = scheduler;
        SingleThread = singleThread;
        Reactor = new Reactor(scheduler);
        _shutdownExtra = shutdownExtra;
    }

    public string Key { get; }
    public string Name { get; }
    public Scheduler Scheduler { get; }
    public Reactor Reactor { get; }

    /// <summary>
    /// True when every queued item runs on one OS thread, so a before/after
    /// <see cref="GC.GetAllocatedBytesForCurrentThread"/> sample on that thread is meaningful.
    /// PooledScheduler and PuddleScheduler hop thread-pool threads, so they are false.
    /// </summary>
    public bool SingleThread { get; }

    public bool Broken { get; private set; }
    public string BrokenReason { get; private set; } = "";

    public void Break(string reason)
    {
        if (Broken)
            return;
        Broken = true;
        BrokenReason = reason;
    }

    public void Dispose()
    {
        try
        {
            Shutdown(Scheduler, Name);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  {Name} shutdown: {Wait.Unwrap(ex).Message}");
        }

        try
        {
            _shutdownExtra();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  {Name} cleanup: {ex.Message}");
        }
    }

    public static SchedulerHost Thread() =>
        new("thread", "ThreadScheduler", ThreadScheduler.CreateNew("bench-thread"), true, () => { });

    public static SchedulerHost Pooled() =>
        new("pooled", "PooledScheduler", PooledScheduler.CreateNew("bench-pooled"), false, () => { });

    public static SchedulerHost Dispatcher() =>
        new("dispatcher", "DispatcherScheduler",
            DispatcherScheduler.CreateNew("bench-wpf", ApartmentState.STA), true, () => { });

    public static SchedulerHost WinForms() =>
        new("winforms", "WinFormsScheduler", WinFormsScheduler.CreateNew("bench-winforms"), true, () => { });

    public static SchedulerHost Puddle() =>
        new("puddle", "PuddleScheduler", InternalSchedulers.CreatePuddle("bench-puddle"), false, () => { });

    public static SchedulerHost Circuit()
    {
        var context = new CircuitContext();
        Scheduler scheduler = null!;
        Exception? error = null;
        using var ready = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                scheduler = InternalSchedulers.CreateCircuit();
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                ready.Set();
            }

            if (error != null)
                return;

            foreach (var item in context.Queue.GetConsumingEnumerable())
                item.Callback(item.State);
        })
        {
            IsBackground = true,
            Name = "bench-circuit"
        };
        thread.Start();
        ready.Wait();
        if (error != null)
            throw error;

        void FinishLoop()
        {
            context.Queue.CompleteAdding();
            if (!thread.Join(5_000))
                Console.WriteLine("  circuit loop thread did not exit within 5s");
        }

        return new SchedulerHost("circuit", "CircuitScheduler", scheduler, true, FinishLoop);
    }

    public static void Shutdown(Scheduler scheduler, string name)
    {
        Exception? error = null;
        using var done = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            try
            {
                scheduler.Shutdown();
                InternalSchedulers.WaitUntilFinished(scheduler);
            }
            catch (Exception ex)
            {
                error = Wait.Unwrap(ex);
            }
            finally
            {
                done.Set();
            }
        })
        {
            IsBackground = true,
            Name = "bench-shutdown"
        };
        thread.Start();
        if (!done.Wait(Wait.TimeoutMs))
            throw new BenchmarkTimeoutException(name + ": shutdown timed out");
        if (error != null)
            throw error;
    }

    /// <summary>Queues a barrier after whatever is already queued and waits until the barrier has run.</summary>
    public static void Drain(Scheduler scheduler, string what)
    {
        var runs = new Runs();
        scheduler.Queue(runs.Bump);
        Wait.Until(ref runs.Count, 1, what);
    }
}

sealed class SchedulerKind
{
    public required string Key { get; init; }
    public required string Name { get; init; }
    public required string[] Aliases { get; init; }
    public required Func<SchedulerHost> Start { get; init; }

    public bool Matches(string token) =>
        Key.Equals(token, StringComparison.OrdinalIgnoreCase)
        || Name.Equals(token, StringComparison.OrdinalIgnoreCase)
        || Aliases.Any(a => a.Equals(token, StringComparison.OrdinalIgnoreCase));

    public static readonly SchedulerKind[] All =
    [
        new()
        {
            Key = "thread",
            Name = "ThreadScheduler",
            Aliases = ["thread-scheduler"],
            Start = () => StartWithin("ThreadScheduler", SchedulerHost.Thread)
        },
        new()
        {
            Key = "pooled",
            Name = "PooledScheduler",
            Aliases = ["pool", "pooled-scheduler"],
            Start = () => StartWithin("PooledScheduler", SchedulerHost.Pooled)
        },
        new()
        {
            Key = "dispatcher",
            Name = "DispatcherScheduler",
            Aliases = ["wpf", "dispatcher-scheduler"],
            Start = () => StartWithin("DispatcherScheduler", SchedulerHost.Dispatcher)
        },
        new()
        {
            Key = "winforms",
            Name = "WinFormsScheduler",
            Aliases = ["forms", "winforms-scheduler"],
            Start = () => StartWithin("WinFormsScheduler", SchedulerHost.WinForms)
        },
        new()
        {
            Key = "puddle",
            Name = "PuddleScheduler",
            Aliases = ["wasm", "puddle-scheduler"],
            // Created on the calling thread. CreateNew only constructs the scheduler; the thread that
            // constructed it is the one Execute() would accept. Queued reactions do not use Execute().
            Start = SchedulerHost.Puddle
        },
        new()
        {
            Key = "circuit",
            Name = "CircuitScheduler",
            Aliases = ["blazor-server", "circuit-scheduler"],
            Start = () => StartWithin("CircuitScheduler", SchedulerHost.Circuit)
        }
    ];

    static SchedulerHost StartWithin(string name, Func<SchedulerHost> start)
    {
        SchedulerHost? host = null;
        Exception? error = null;
        using var done = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            try
            {
                host = start();
            }
            catch (Exception ex)
            {
                error = Wait.Unwrap(ex);
            }
            finally
            {
                done.Set();
            }
        })
        {
            IsBackground = true,
            Name = "bench-start"
        };
        thread.Start();
        if (!done.Wait(Wait.TimeoutMs))
            throw new BenchmarkTimeoutException(name + ": CreateNew timed out");
        if (error != null)
            throw error;
        return host!;
    }
}

/// <summary>
/// PuddleScheduler and CircuitScheduler are internal. The benchmark reaches them by reflection
/// so the library surface stays unchanged.
/// </summary>
static class InternalSchedulers
{
    static readonly Assembly Blazor = typeof(FluorineServiceCollectionExtensions).Assembly;
    static readonly MethodInfo WaitMethod = typeof(Scheduler).GetMethod(
        "WaitUntilFinished",
        BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("Scheduler.WaitUntilFinished is missing.");

    public static void WaitUntilFinished(Scheduler scheduler) => WaitMethod.Invoke(scheduler, null);

    public static Scheduler CreatePuddle(string name)
    {
        var type = Blazor.GetType("Fluorine.PuddleScheduler")
            ?? throw new InvalidOperationException("Fluorine.PuddleScheduler was not found in Fluorine.Blazor.");
        var method = type.GetMethod(
            "CreateNew",
            BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly,
            null,
            [typeof(string)],
            null)
            ?? throw new InvalidOperationException("PuddleScheduler.CreateNew(string) was not found.");
        try
        {
            return (Scheduler)method.Invoke(null, [name])!;
        }
        catch (TargetInvocationException ex)
        {
            throw Wait.Unwrap(ex);
        }
    }

    public static Scheduler CreateCircuit()
    {
        var type = Blazor.GetType("Fluorine.CircuitScheduler")
            ?? throw new InvalidOperationException("Fluorine.CircuitScheduler was not found in Fluorine.Blazor.");
        var ctor = type.GetConstructor(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null,
            Type.EmptyTypes,
            null)
            ?? throw new InvalidOperationException("CircuitScheduler's constructor was not found.");
        try
        {
            return (Scheduler)ctor.Invoke(null)!;
        }
        catch (TargetInvocationException ex)
        {
            throw Wait.Unwrap(ex);
        }
    }
}

/// <summary>Queues posted callbacks. The circuit loop runs them one at a time, in post order.</summary>
sealed class CircuitContext : SynchronizationContext
{
    public readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> Queue = new();

    public override void Post(SendOrPostCallback d, object? state)
    {
        try
        {
            Queue.Add((d, state));
        }
        catch (InvalidOperationException)
        {
            // The loop has ended. A late post has nowhere to go.
        }
    }

    public override void Send(SendOrPostCallback d, object? state) =>
        throw new NotSupportedException("The benchmark circuit loop only posts.");
}
