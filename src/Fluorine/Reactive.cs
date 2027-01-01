using System;
using System.Threading;

namespace Fluorine;

/// <summary>
/// Library-wide entry points: the error log for exceptions that have no caller, and the shutdown of every scheduler.
/// </summary>
/// <remarks>Every scheduler announces itself here; nothing has to be registered by hand.</remarks>
public static class Reactive
{
    /// <summary>
    /// Receives every exception that has no caller to go to: from a reaction or from a queued action.
    /// Attach a handler to log them your own way.
    /// </summary>
    /// <remarks>
    /// The handler runs on the thread where the exception happened. Without a handler, a warning is written
    /// to the console. When a handler throws, a warning with both exceptions is written to the console and
    /// the loop continues. <see cref="ReactiveException"/> is thrown to its caller and does not come here.
    /// </remarks>
    /// <example>
    /// <code>
    /// Reactive.UnhandledException += ex =&gt; log.Error(ex, "Unhandled exception in Fluorine");
    /// </code>
    /// </example>
    public static event Action<Exception> UnhandledException;

    static volatile IReactiveMonitor _monitor;

    /// <summary>
    /// The active monitor, or null when monitoring is off.
    /// </summary>
    public static IReactiveMonitor Monitor
    {
        get => _monitor;
        set => _monitor = value;
    }

    internal static void OnMonitorException(IReactiveMonitor monitor)
    {
        Interlocked.CompareExchange(ref _monitor, null, monitor);
    }

    /// <summary>
    /// Shuts down every scheduler and waits until they have finished. Call it when the application exits.
    /// </summary>
    /// <remarks>
    /// It requests the shutdown of all schedulers without waiting between them, then waits for all of them,
    /// except the scheduler of the calling thread, which it does not wait for. It can be called from inside a
    /// reaction. The rules of <see cref="Scheduler.Shutdown"/> apply to each scheduler: work that is still
    /// queued does not run, so finish what must happen first.
    /// </remarks>
    public static void Shutdown()
    {
        var schedulers = Scheduler.SnapshotAll();
        foreach (var t in schedulers)
            t.Shutdown();
        foreach (var t in schedulers)
            t.WaitUntilFinished();
    }

    internal static void OnUnhandledException(Exception exception)
    {
        if (exception == null)
            return;
        var monitor = _monitor;
        if (monitor != null)
            MonitorHooks.UnhandledException(monitor, Reaction.Current, exception);
        try
        {
            var handler = UnhandledException;
            if (handler == null)
                Console.WriteLine($"Fluorine warning: {exception}");
            else
                handler(exception);
        }
        catch (Exception handlerEx)
        {
            Console.WriteLine($"Fluorine warning: {exception}");
            Console.WriteLine($"Fluorine warning: handler threw: {handlerEx}");
        }
    }
        
    /// <summary>
    /// Runs a user action and logs any exception it throws through
    /// <see cref="Reactive.UnhandledException"/>.
    /// </summary>
    /// <param name="action">The action to run. Null does nothing.</param>
    internal static void SafeInvoke(Action action)
    {
        try
        {
            action?.Invoke();
        }
        catch (Exception ex)
        {
            OnUnhandledException(ex);
        }
    }
}