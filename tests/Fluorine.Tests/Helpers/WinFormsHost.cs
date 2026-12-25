using System;
using System.Threading;
using System.Windows.Forms;

namespace Fluorine;

sealed class WinFormsHost : IDisposable
{
    readonly ManualResetEventSlim _ready = new(false);
    readonly ManualResetEventSlim _exited = new(false);
    private Form _form;
    private Exception _startError;

    public WinFormsScheduler Scheduler { get; private set; }
    public SynchronizationContext Context { get; private set; }

    public WinFormsHost()
    {
        var thread = new Thread(() =>
        {
            try
            {
                WindowsFormsSynchronizationContext.AutoInstall = true;
                _form = new Form
                {
                    WindowState = FormWindowState.Minimized,
                    ShowInTaskbar = false,
                    Opacity = 0,
                    Width = 1,
                    Height = 1
                };
                _ = _form.Handle;
                if (!(SynchronizationContext.Current is WindowsFormsSynchronizationContext))
                {
                    SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                }
                Context = SynchronizationContext.Current;
                Scheduler = WinFormsScheduler.AttachToCurrent();
                _ready.Set();
                Application.Run(_form);
            }
            catch (Exception ex)
            {
                _startError = ex;
                _ready.Set();
            }
            finally
            {
                _exited.Set();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Name = "Fluorine WinForms test";
        thread.Start();
        if (!_ready.Wait(TimeSpan.FromSeconds(15)))
            throw new TimeoutException("WinForms host did not start.");
        if (Scheduler == null)
            throw new InvalidOperationException("WinForms host failed: " + _startError);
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
        WaitUntil.Event(done, "WinForms OnScheduler");
        if (error != null)
            throw new Exception("Queued action failed.", error);
    }

    public void Dispose()
    {
        try
        {
            if (Scheduler is { IsFinishing: false })
                Scheduler.Shutdown();
        }
        catch
        {
        }
        try
        {
            var form = _form;
            var ctx = Context;
            if (form != null && ctx != null)
            {
                ctx.Post(_ =>
                {
                    try
                    {
                        if (!form.IsDisposed)
                            form.Close();
                        Application.ExitThread();
                    }
                    catch
                    {
                    }
                }, null);
            }
        }
        catch
        {
        }
        _exited.Wait(TimeSpan.FromSeconds(10));
    }
}