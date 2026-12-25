using System;
using System.Threading;
using Xunit;

namespace Fluorine;

public abstract class AcceptanceTest : IDisposable
{
    public void Dispose()
    {
        try
        {
            if (Reaction.Current != null)
                return;
            Reactive.Shutdown();
        }
        catch (Exception)
        {
        }
    }

    protected static void AssertPromptShutdown()
    {
        var done = new ManualResetEvent(false);
        Exception error = null;
        var thread = new Thread(() =>
        {
            try
            {
                Reactive.Shutdown();
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                done.Set();
            }
        })
        {
            IsBackground = true
        };
        thread.Start();
        Assert.True(done.WaitOne(2000), "Reactive.Shutdown did not return promptly");
        Assert.Null(error);
    }
}