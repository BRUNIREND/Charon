using System.Windows;

namespace Charon;

public partial class App : Application
{
    public App()
    {
        DispatcherUnhandledException += (_, e) =>
        {
            MessageBox.Show(e.Exception.ToString(), "Charon споткнулся", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        };
    }
}
