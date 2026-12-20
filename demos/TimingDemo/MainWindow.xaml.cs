using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;

namespace TimingDemo;

public partial class MainWindow : Window
{
    TimingData td;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = td = new TimingData();
    }

    private void ButtonBase_OnClick(object sender, RoutedEventArgs e)
    {
        td.Clicks++;
    }
}