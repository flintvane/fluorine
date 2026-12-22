using System;
using System.Threading;

namespace Fluorine;

sealed class ManualScheduler : Scheduler
{
    int _scheduleCalls;
    public int ScheduleCalls => Volatile.Read(ref _scheduleCalls);
    public Exception Bomb;
    
    protected override void OnQueueModified()
    {
        var bomb = Bomb;
        if (bomb != null) throw bomb;
        Interlocked.Increment(ref _scheduleCalls);
    }
    
    public void Pump()
    {
        while (true)
        {
            Reaction reaction;
            Action action;
            lock (this)
            {
                if (!_queue.TryDequeueDue(Now, out reaction, out action, out _))
                    return;
            }

            var previous = SwapCurrent(this);
            if (reaction != null)
                Run(reaction);
            else if (action != null)
                Reactive.SafeInvoke(action);
            SwapCurrent(previous);
        }
    }

    public void ForceRun(Reaction reaction) 
        => Run(reaction);
}