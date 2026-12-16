using System;

namespace Fluorine
{
    /// <summary>
    /// Assumes a single event pump and no other threads. This enables us to execute a reaction immediately if nothing
    /// else is running, without even going through the queue. Nested reaction execution is supported. Needless to say
    /// this is here for Blazor and for noone else
    /// </summary>
    internal sealed class PuddleScheduler : PooledScheduler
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

        /// <inheritdoc />
        protected internal override void Execute(Reaction reaction)
        {
            if (Environment.CurrentManagedThreadId != _threadId)
                throw new ReactiveException("A puddle scheduler can only execute on the thread that created it");
            var previous = SwapCurrent(this);
            try
            {
                base.Execute(reaction);
            }
            finally
            {
                SwapCurrent(previous);
            }
        }
    }
}
