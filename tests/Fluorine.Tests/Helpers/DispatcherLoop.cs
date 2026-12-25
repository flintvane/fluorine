using System;
using System.Diagnostics;
using System.Threading;
using System.Windows.Threading;

namespace Fluorine;

sealed class DispatcherLoop : IDisposable
{
    public Thread Thread;

    public Dispatcher Dispatcher;

    public DispatcherScheduler Scheduler;

    readonly ManualResetEvent _ready = new(false);

    Exception _error;

    public static DispatcherLoop Start()
    {
        var loop = new DispatcherLoop();
        var thread = new Thread(loop.Run)
        {
            IsBackground = true
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Name = "acceptance-dispatcher";
        loop.Thread = thread;
        thread.Start();
        Harness.Wait(loop._ready, 10000, "dispatcher loop");
        if (loop._error != null)
            throw new InvalidOperationException("dispatcher loop failed", loop._error);
        return loop;
    }

    void Run()
    {
        try
        {
            Dispatcher = Dispatcher.CurrentDispatcher;
            Scheduler = DispatcherScheduler.AttachToCurrent();
            _ready.Set();
            Dispatcher.Run();
        }
        catch (Exception ex)
        {
            _error = ex;
            _ready.Set();
        }
    }

    public void Dispose()
    {
        try
        {
            Scheduler?.Shutdown();
        }
        catch (Exception e)
        {
            Debug.WriteLine(e.Message);
        }
        try
        {
            if (Dispatcher != null && !Dispatcher.HasShutdownStarted)
                Dispatcher.InvokeShutdown();
        }
        catch (Exception)
        {
        }

        Thread?.Join(Harness.TimeoutMs);
    }
}