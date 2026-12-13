using System;
using System.Collections.Generic;
using System.Threading;

namespace Fluorine
{
    /// <summary>
    /// Assumes a single event pump and no other threads. This enables us to execute a reaction immediately if nothing
    /// else is running, without even going through the queue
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
        public void Execute(Reaction r)
        {
            if (Environment.CurrentManagedThreadId != _threadId)
                throw new ReactiveException("A puddle scheduler can only execute on the thread that created it");
            var previous = SwapCurrent(this);
            if (previous != null) throw new ReactiveException("Cannot execute a reaction when another one is running");
            Run(r);
            SwapCurrent(previous);
        }
    }
}