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

    protected override void InitiateShutdown() => FinishShutdown();

    public void Pump()
    {
        while (true)
        {
            object exe;
            lock (this)
            {
                exe = Dequeue(Now, out _);
                if (exe == null) return;
            }

            var previous = SwapCurrent(this);
            RunObject(exe);
            SwapCurrent(previous);
        }
    }

    public void ForceRun(Reaction reaction)
        => RunObject(reaction);
}