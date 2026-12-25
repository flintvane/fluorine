
using System;
using System.Threading;

namespace Fluorine;

sealed class ThreadHost(Action initial = null) : IDisposable
{
    public ThreadScheduler Scheduler { get; private set; } = ThreadScheduler.CreateNew("test", initial);

    public Reactor NewReactor()
    {
        return new Reactor(Scheduler);
    }

    public void OnScheduler(Action action)
    {
        var done = new ManualResetEventSlim(false);
        Exception error = null;
        Scheduler.Queue(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                done.Set();
            }
        });
        WaitUntil.Event(done, "OnScheduler");
        if (error != null)
            throw new Exception("Queued action failed.", error);
    }

    public void Dispose()
    {
        Scheduler?.Shutdown();
    }
}