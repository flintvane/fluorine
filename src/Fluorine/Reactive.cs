using System;

namespace Fluorine
{
    /// <summary>
    /// Library-wide entry points: the error log for exceptions that have no caller, and the shutdown of every scheduler.
    /// </summary>
    /// <remarks>Every scheduler announces itself here; nothing has to be registered by hand.
    /// See semantics-cs.md 3.9, 3.11 and 7.1.</remarks>
    public static class Reactive
    {
        /// <summary>
        /// Receives every exception that has no caller to go to: from a reaction, from a queued action, or from
        /// the initial action of <c>CreateNew</c>. Attach a handler to log them your own way.
        /// </summary>
        /// <remarks>
        /// The handler runs on the thread where the exception happened. Without a handler, a warning is written
        /// to the console. When a handler throws, a warning with both exceptions is written to the console and
        /// the loop continues. <see cref="ReactiveException"/> is thrown to its caller and does not come here.
        /// See semantics-cs.md 7.1–7.3.
        /// </remarks>
        /// <example>
        /// <code>
        /// Reactive.UnhandledException += ex =&gt; log.Error(ex, "Unhandled exception in Fluorine");
        /// </code>
        /// </example>
        public static event Action<Exception> UnhandledException;

        /// <summary>
        /// Finishes every scheduler. Call it when the application exits.
        /// </summary>
        /// <remarks>
        /// It tells all schedulers to finish without waiting between them, and returns when all have finished.
        /// The rules of <see cref="Scheduler.Shutdown"/> apply to each. See semantics-cs.md 3.8 and 3.11.
        /// </remarks>
        /// <exception cref="ReactiveException">Called from inside a reaction.</exception>
        public static void Shutdown()
        {
            if (Reaction.Current != null)
                throw new ReactiveException("Cannot shut down from inside a reaction.");

            var schedulers = Scheduler.SnapshotAll();
            foreach (var t in schedulers)
                t.RequestShutdown();

            var current = Scheduler.Current;
            current?.DrainAndFinishOnOwnerThread();

            foreach (var t in schedulers)
                t.WaitUntilFinished();
        }

        internal static void OnUnhandledException(Exception exception)
        {
            if (exception == null)
                return;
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
        /// <remarks>See semantics-cs.md 3.3 and 7.3.</remarks>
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
}