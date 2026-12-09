using System.ComponentModel;
using System.Windows;
using Acaia.Example.Wpf.ViewModels;

namespace Acaia.Example.Wpf;

/// <summary>The only window. It shows the scan screen or the screen of one scale.</summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel model = new();
    private bool isShuttingDown;

    /// <summary>Creates the window.</summary>
    public MainWindow()
    {
        InitializeComponent();
        DataContext = model;
    }

    /// <summary>Disconnects every scale before the window closes, so that each link is closed.</summary>
    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (isShuttingDown)
        {
            return;
        }
        e.Cancel = true;
        isShuttingDown = true;
        try
        {
            await model.ShutDownAsync();
        }
        catch (Exception error)
        {
            // The window closes all the same. Windows drops the links when the process exits.
            System.Diagnostics.Trace.TraceError($"disconnecting at shutdown failed: {error}");
        }
        finally
        {
            Close();
        }
    }
}
