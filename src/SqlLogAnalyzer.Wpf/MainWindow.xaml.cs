using System.Windows;
using SqlLogAnalyzer.Wpf.ViewModels;

namespace SqlLogAnalyzer.Wpf;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainViewModel();
    }
}
