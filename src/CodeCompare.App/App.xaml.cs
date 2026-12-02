using System.Windows;
using System.Windows.Threading;
using CodeCompare.App.Services;

namespace CodeCompare.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnUnhandledException;

        SettingsService.Load();
        ThemeManager.Apply(SettingsService.Current.Theme);

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
        window.OpenFromArguments(e.Args);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SettingsService.Save();
        base.OnExit(e);
    }

    private static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.Message, "Code Compare - error inesperado", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
