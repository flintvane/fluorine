using System;

namespace Fluorine
{
    /// <summary>
    /// Assumes a single event pump and no other threads. This enables us to execute a reaction immediately if nothing
    /// else is running, without even going through the queue. Nested reaction execution is supported. Needless to say
    /// this is here for Blazor and for noone else
    /// </summary>
    public sealed class PuddleScheduler : PooledScheduler
    {
        // The one thread this scheduler lives on: the thread that created it.
        private readonly int _threadId = Environment.CurrentManagedThreadId;

        private PuddleScheduler(string name): base(name)
        {}
       
        public new static PuddleScheduler CreateNew(string name)
        {
            ValidateSchedulerName(name);
            return new PuddleScheduler(name);
        }
        
        /// <summary>
        /// Can only be called when no other action is running. Executes the reaction immediately and registers
        /// all reads. 
        /// </summary>
        /// <param name="r"></param>
        /// <exception cref="ReactiveException"></exception>
        internal void Execute(Reaction r)
        {
            if (Environment.CurrentManagedThreadId != _threadId)
                throw new ReactiveException("A puddle scheduler can only execute on the thread that created it");
            var previous = SwapCurrent(this);
            if (previous != null) ExecuteInside(r);
            else Run(r);
            SwapCurrent(previous);
        }

        private void ExecuteInside(Reaction reaction)
        {
            if (Reaction.IsRecording)
                throw new ReactiveException("Cannot execute a reaction when another one is running");
            var beforeR = CurrentReaction;
            var beforeP = PauseCount;
            try
            {
                CurrentReaction = null;
                PauseCount = 0;
                Run(reaction);
            }
            finally
            {
                CurrentReaction = beforeR;
                PauseCount = beforeP;
            }
        }
    }
}