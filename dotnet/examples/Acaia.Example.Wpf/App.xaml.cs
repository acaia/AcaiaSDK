using System.Windows;
using System.Windows.Threading;

namespace Acaia.Example.Wpf;

/// <summary>The example application.</summary>
public partial class App : Application
{
    /// <summary>Starts the application, and shows an error that nothing else handled instead of closing.</summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;
    }

    /// <summary>Shows an error that reached the dispatcher, and keeps the application running.</summary>
    private static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        System.Diagnostics.Trace.TraceError($"unhandled error: {e.Exception}");
        MessageBox.Show(e.Exception.Message, "Acaia Example", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
