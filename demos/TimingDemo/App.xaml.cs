using System.Configuration;
using System.Data;
using System.Windows;
using Fluorine;

namespace TimingDemo;

public partial class App
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherScheduler.AttachToCurrent();
        base.OnStartup(e);
    }
}