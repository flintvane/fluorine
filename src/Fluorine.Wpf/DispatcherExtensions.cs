using System;
using System.Windows.Threading;

namespace Fluorine;

/// <summary>
/// Extension methods for the WPF <see cref="Dispatcher"/>.
/// </summary>
public static class DispatcherExtensions
{
    /// <summary>
    /// Posts <paramref name="action"/> to the dispatcher without blocking and without running it inline. An
    /// exception from the action is logged through <see cref="Reactive.UnhandledException"/>.
    /// </summary>
    /// <param name="dispatcher">The dispatcher that runs the action.</param>
    /// <param name="action">The work to run. Null does nothing.</param>
    /// <param name="priority">The dispatcher priority of the work.</param>
    public static void Queue(this Dispatcher dispatcher, Action action, DispatcherPriority priority = DispatcherPriority.Normal)
    {
        dispatcher.InvokeAsync(
            ()=>Reactive.SafeInvoke(action), 
            priority);
    }
}