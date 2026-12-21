using Fluorine;

namespace TimingDemo;

// The WinForms version of TimingDemo. It shows the same TimingData as the
// WPF window (demos/TimingDemo), in a WinForms form on a WinFormsScheduler.
static class Program
{
    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new TimingForm());
        Reactive.Shutdown();
    }
}