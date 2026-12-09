namespace Acaia.Example.Wpf.ViewModels;

/// <summary>The state of the window: the scan screen, or the screen of one connected scale.</summary>
public sealed class MainViewModel : ObservableObject
{
    private ObservableObject current;

    /// <summary>Creates the window state with the scan screen showing.</summary>
    public MainViewModel()
    {
        Scan = new ScanViewModel(Open, CloseScale);
        current = Scan;
    }

    /// <summary>The scan screen. It owns the connections, so they survive going back to it.</summary>
    public ScanViewModel Scan { get; }

    /// <summary>The view model of the screen that shows.</summary>
    public ObservableObject Current
    {
        get => current;
        private set => Set(ref current, value);
    }

    /// <summary>Stops the scan and disconnects every scale.</summary>
    public async Task ShutDownAsync()
    {
        if (Current is ScaleViewModel open)
        {
            CloseScale(open.Scale);
        }
        await Scan.DisconnectAllAsync();
    }

    /// <summary>Shows the screen of a connected scale.</summary>
    private void Open(ScaleViewModel scale) => Current = scale;

    /// <summary>Goes back to the scan screen if the screen of this scale shows. The scale stays connected.</summary>
    private void CloseScale(Acaia.Sdk.AcaiaScale scale)
    {
        if (Current is ScaleViewModel open && open.Scale == scale)
        {
            open.StopObserving();
            Current = Scan;
        }
    }
}
