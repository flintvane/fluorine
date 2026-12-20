using System.Windows;

namespace TimingDemo;

public partial class MainWindow : Window
{
    // The model is created on the dispatcher thread, where App attached
    // the DispatcherScheduler, so its reactions run on that scheduler.
    // Setting DataContext attaches the bindings in the XAML.
    readonly TimingData _data;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _data = new TimingData();
    }

    void Fetch_Click(object sender, RoutedEventArgs e)
    {
        _data.Clicks++;
    }
}
