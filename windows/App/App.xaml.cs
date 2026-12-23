using System.Windows;

namespace ImagePrinter;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, x) =>
        {
            x.Handled = true;
            MessageBox.Show($"Something went wrong: {x.Exception.Message}", "ImagePrinter", MessageBoxButton.OK, MessageBoxImage.Warning);
        };
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
        // Files dropped on the program's icon, or "Open with".
        if (e.Args.Length > 0) window.AddFiles(e.Args);
    }
}
