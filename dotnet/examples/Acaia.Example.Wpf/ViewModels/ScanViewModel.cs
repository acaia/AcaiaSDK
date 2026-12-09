using System.Collections.ObjectModel;
using System.Windows.Input;
using Acaia.Sdk;

namespace Acaia.Example.Wpf.ViewModels;

/// <summary>Where to look for scales.</summary>
public enum ScaleSource
{
    /// <summary>Real scales, over Bluetooth.</summary>
    Bluetooth,

    /// <summary>The simulated scale that is built into the SDK.</summary>
    Simulated,
}

/// <summary>
/// The state of the scan screen. Each step is started by the user: scanning, connecting, opening a
/// connected scale, and disconnecting.
/// </summary>
/// <remarks>
/// The view model owns the connections. A scale stays connected when its screen closes, until the
/// user disconnects it or the link drops. Every method runs on the UI thread, and the awaits in it
/// continue there through the dispatcher's synchronization context, so the SDK's updates reach the
/// bound properties on the dispatcher.
/// </remarks>
public sealed class ScanViewModel : ObservableObject
{
    /// <summary>
    /// How often the app asks a scale to report: the weight every 0.1 seconds, the timer every 0.2
    /// seconds, and the battery level every 20 seconds.
    /// </summary>
    public static readonly EventIntervals Intervals =
        new(TimeSpan.FromSeconds(0.1), TimeSpan.FromSeconds(0.2), TimeSpan.FromSeconds(20));

    private readonly Action<ScaleViewModel> show;
    private readonly Action<AcaiaScale> close;

    /// <summary>One central per source, created when the source is first used.</summary>
    private readonly Dictionary<ScaleSource, AcaiaCentral> centrals = [];

    private ScaleSource source = ScaleSource.Bluetooth;
    private bool isScanning;
    private string? errorMessage;
    private CancellationTokenSource? scan;

    /// <summary>Cancels the connections that are still being made when the application closes.</summary>
    private readonly CancellationTokenSource lifetime = new();

    /// <summary>The connections that are being made. Used on the UI thread only.</summary>
    private readonly List<Task> connecting = [];

    /// <summary>Creates the scan screen.</summary>
    /// <param name="show">Shows the screen of a scale.</param>
    /// <param name="close">Closes the screen of a scale, if it shows.</param>
    public ScanViewModel(Action<ScaleViewModel> show, Action<AcaiaScale> close)
    {
        this.show = show;
        this.close = close;
        ScanCommand = new RelayCommand(StartScan, ReportError, () => !IsScanning);
        StopCommand = new RelayCommand(StopScan, () => IsScanning);
    }

    /// <summary>The scales found by the scans, and the scales that are connected.</summary>
    public ObservableCollection<ScaleRowViewModel> Scales { get; } = [];

    /// <summary>Whether real scales are looked for. Changing the source stops the scan.</summary>
    public bool IsBluetooth
    {
        get => source == ScaleSource.Bluetooth;
        set => SelectSource(value ? ScaleSource.Bluetooth : ScaleSource.Simulated);
    }

    /// <summary>Whether the simulated scale is looked for.</summary>
    public bool IsSimulated
    {
        get => source == ScaleSource.Simulated;
        set => SelectSource(value ? ScaleSource.Simulated : ScaleSource.Bluetooth);
    }

    /// <summary>Whether a scan is running.</summary>
    public bool IsScanning
    {
        get => isScanning;
        private set => Set(ref isScanning, value);
    }

    /// <summary>The last error, as text for the user.</summary>
    public string? ErrorMessage
    {
        get => errorMessage;
        private set
        {
            if (Set(ref errorMessage, value))
            {
                Raise(nameof(HasError));
            }
        }
    }

    /// <summary>Whether there is an error to show.</summary>
    public bool HasError => ErrorMessage is not null;

    /// <summary>Starts a scan.</summary>
    public ICommand ScanCommand { get; }

    /// <summary>Stops the scan.</summary>
    public ICommand StopCommand { get; }

    /// <summary>Shows a failure to the user.</summary>
    public void ReportError(Exception error) => ErrorMessage = error.Message;

    /// <summary>
    /// Stops the scan and connects to the scale of a row: Windows connects less reliably while it
    /// scans. The scale stays connected until it is disconnected or the link drops.
    /// </summary>
    public async Task ConnectAsync(ScaleRowViewModel row)
    {
        StopScan();
        row.Status = ConnectionStatus.Connecting;
        ErrorMessage = null;
        try
        {
            var attempt = Central(row.Source).ConnectAsync(row.Scale, Intervals, lifetime.Token);
            connecting.Add(attempt);
            AcaiaScale connected;
            try
            {
                connected = await attempt;
            }
            finally
            {
                connecting.Remove(attempt);
            }
            row.Connection = connected;
            row.Status = ConnectionStatus.Connected;
            _ = WatchAsync(row, connected);
        }
        catch (Exception)
        {
            row.Status = ConnectionStatus.Disconnected;
            throw;
        }
        finally
        {
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Shows the screen of the connected scale of a row.</summary>
    public void Open(ScaleRowViewModel row)
    {
        if (row.Connection is { } connected)
        {
            show(new ScaleViewModel(connected, close));
        }
    }

    /// <summary>Disconnects the scale of a row. Its screen closes if it shows.</summary>
    public async Task DisconnectAsync(ScaleRowViewModel row)
    {
        if (row.Connection is not { } connected)
        {
            return;
        }
        close(connected);
        await connected.DisconnectAsync();
    }

    /// <summary>Stops the scan and disconnects every scale, so that each link is closed.</summary>
    public async Task DisconnectAllAsync()
    {
        StopScan();
        // A connection still being made ends, and closes its link, before the scales disconnect.
        await lifetime.CancelAsync();
        await Task.WhenAll(connecting.ToList().Select(SettleAsync));
        var connected = Scales.Select(row => row.Connection).OfType<AcaiaScale>().ToList();
        await Task.WhenAll(connected.Select(scale => scale.DisconnectAsync()));
    }

    /// <summary>Waits for a connection attempt that was cancelled at shutdown, whatever its outcome.</summary>
    private static async Task SettleAsync(Task attempt)
    {
        try
        {
            await attempt;
        }
        catch (Exception error) when (error is OperationCanceledException or AcaiaException)
        {
            // Expected while the application closes: the attempt was cancelled or failed.
            System.Diagnostics.Trace.TraceInformation($"a connection attempt ended at shutdown: {error.Message}");
        }
    }

    /// <summary>Selects where to look for scales. Changing it stops the scan.</summary>
    private void SelectSource(ScaleSource selected)
    {
        if (selected == source)
        {
            return;
        }
        source = selected;
        Raise(nameof(IsBluetooth));
        Raise(nameof(IsSimulated));
        StopScan();
        RemoveDisconnectedScales();
    }

    /// <summary>Starts a scan on the selected source. Scales that are not connected leave the list.</summary>
    private async Task StartScan()
    {
        StopScan();
        RemoveDisconnectedScales();
        ErrorMessage = null;
        IsScanning = true;
        var scanned = source;
        var cancellation = new CancellationTokenSource();
        scan = cancellation;
        try
        {
            await foreach (var found in Central(scanned).ScanAsync(cancellation.Token))
            {
                Found(found, scanned);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Stopped by StopScan, which has already updated the state.
        }
        catch (AcaiaException error)
        {
            ErrorMessage = error.Message;
        }
        finally
        {
            if (scan == cancellation)
            {
                scan = null;
                IsScanning = false;
            }
            cancellation.Dispose();
        }
    }

    /// <summary>Stops the running scan. The scales found so far stay in the list.</summary>
    private void StopScan()
    {
        scan?.Cancel();
        scan = null;
        IsScanning = false;
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Adds a scale to the list, or updates it when it is already there.</summary>
    private void Found(DiscoveredScale found, ScaleSource scanned)
    {
        if (Scales.FirstOrDefault(row => row.Scale.Id == found.Id) is { } existing)
        {
            existing.Scale = found;
            return;
        }
        Scales.Add(new ScaleRowViewModel(found, scanned, this));
    }

    /// <summary>Removes the scales that are neither connected nor connecting from the list.</summary>
    private void RemoveDisconnectedScales()
    {
        foreach (var row in Scales.Where(row => row.Status == ConnectionStatus.Disconnected).ToList())
        {
            Scales.Remove(row);
        }
    }

    /// <summary>Follows the connection state of a scale, so that the list shows when the link drops.</summary>
    private async Task WatchAsync(ScaleRowViewModel row, AcaiaScale connected)
    {
        try
        {
            await foreach (var state in connected.ConnectionStates())
            {
                if (!state.IsConnected && row.Connection == connected)
                {
                    ConnectionEnded(row, connected, state.Reason);
                }
            }
        }
        catch (Exception error)
        {
            ReportError(error);
        }
    }

    /// <summary>Forgets a connection that ended, and closes the screen of its scale.</summary>
    private void ConnectionEnded(ScaleRowViewModel row, AcaiaScale connected, DisconnectReason? reason)
    {
        row.Connection = null;
        row.Status = ConnectionStatus.Disconnected;
        CommandManager.InvalidateRequerySuggested();
        close(connected);
        if (reason == DisconnectReason.ConnectionLost)
        {
            ErrorMessage = $"The connection to {connected.Name} was lost.";
        }
    }

    /// <summary>Returns the central for a source, creating it at the first use.</summary>
    private AcaiaCentral Central(ScaleSource scanned)
    {
        if (!centrals.TryGetValue(scanned, out var central))
        {
            central = scanned == ScaleSource.Simulated ? AcaiaCentral.Simulated() : new AcaiaCentral();
            centrals[scanned] = central;
        }
        return central;
    }
}
