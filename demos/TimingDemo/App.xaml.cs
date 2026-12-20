using System.Windows;
using Fluorine;

namespace TimingDemo;

public partial class App
{
    // Makes the dispatcher thread's scheduler a DispatcherScheduler,
    // which honours timed runs.
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherScheduler.AttachToCurrent();
        base.OnStartup(e);
    }
}
