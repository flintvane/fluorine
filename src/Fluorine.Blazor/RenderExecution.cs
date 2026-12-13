using System;

namespace Fluorine
{
    /// <summary>
    /// A scheduler that can run a reaction right now, from inside a Blazor render, when the caller is on the
    /// scheduler's logical thread. <see cref="AutoRender"/> uses it.
    /// </summary>
    internal interface IRenderScheduler
    {
        /// <summary>Runs <paramref name="reaction"/> immediately, recorded. Must be called on the scheduler's logical thread.</summary>
        void Execute(Reaction reaction);
    }

    /// <summary>
    /// The Execute logic shared by the puddle (WASM) and the circuit scheduler (server).
    /// </summary>
    internal static class RenderExecution
    {
        /// <summary>
        /// Runs <paramref name="reaction"/> on <paramref name="scheduler"/>, on the calling thread. Outside an item it
        /// is a plain run. Inside one of the scheduler's own items (Blazor rendered synchronously inside a reaction) the
        /// running reaction must be paused; its CurrentReaction and PauseCount are saved and restored around the run.
        /// </summary>
        internal static void Execute(Scheduler scheduler, Reaction reaction, Action<Reaction> run)
        {
            var previous = Scheduler.SwapCurrent(scheduler);
            try
            {
                if (previous != null) ExecuteInside(scheduler, reaction, run);
                else run(reaction);
            }
            finally
            {
                Scheduler.SwapCurrent(previous);
            }
        }

        static void ExecuteInside(Scheduler scheduler, Reaction reaction, Action<Reaction> run)
        {
            if (Reaction.IsRecording)
                throw new ReactiveException("Cannot execute a reaction when another one is running");
            var beforeR = scheduler.CurrentReaction;
            var beforeP = scheduler.PauseCount;
            try
            {
                scheduler.CurrentReaction = null;
                scheduler.PauseCount = 0;
                run(reaction);
            }
            finally
            {
                scheduler.CurrentReaction = beforeR;
                scheduler.PauseCount = beforeP;
            }
        }
    }
}
