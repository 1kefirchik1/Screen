using System.Windows;

namespace PhoneCast;

public partial class App : Application
{
    public App()
    {
        // Любая неожиданная ошибка показывается окном, а не закрывает приложение.
        DispatcherUnhandledException += (_, e) =>
        {
            MessageBox.Show(e.Exception.Message, "PhoneCast", MessageBoxButton.OK, MessageBoxImage.Warning);
            e.Handled = true;
        };
    }
}
