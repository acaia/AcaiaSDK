using Acaia.Sdk;

namespace Acaia.Example.Wpf.ViewModels;

/// <summary>The connection state of a scale in the list.</summary>
public enum ConnectionStatus
{
    /// <summary>Not connected.</summary>
    Disconnected,

    /// <summary>A connection attempt is in progress.</summary>
    Connecting,

    /// <summary>Connected and sending data.</summary>
    Connected,
}

/// <summary>One scale in the list of the scan screen, with its connection.</summary>
public sealed class ScaleRowViewModel : ObservableObject
{
    private DiscoveredScale scale;
    private ConnectionStatus status;

    /// <summary>Creates a row for a scale found on a source.</summary>
    public ScaleRowViewModel(DiscoveredScale scale, ScaleSource source, ScanViewModel owner)
    {
        this.scale = scale;
        Source = source;
        ConnectCommand = new RelayCommand(() => owner.ConnectAsync(this), owner.ReportError, () => Status == ConnectionStatus.Disconnected);
        OpenCommand = new RelayCommand(() => owner.Open(this), () => Status == ConnectionStatus.Connected);
        DisconnectCommand = new RelayCommand(() => owner.DisconnectAsync(this), owner.ReportError, () => Status == ConnectionStatus.Connected);
    }

    /// <summary>The scale, as the latest scan reported it.</summary>
    public DiscoveredScale Scale
    {
        get => scale;
        set
        {
            if (Set(ref scale, value))
            {
                Raise(nameof(Name));
                Raise(nameof(Details));
            }
        }
    }

    /// <summary>The source the scale was found on, so that it is connected through the same central.</summary>
    public ScaleSource Source { get; }

    /// <summary>The connected scale, or <see langword="null"/>.</summary>
    public AcaiaScale? Connection { get; set; }

    /// <summary>The connection state.</summary>
    public ConnectionStatus Status
    {
        get => status;
        set
        {
            if (Set(ref status, value))
            {
                Raise(nameof(Details));
            }
        }
    }

    /// <summary>The Bluetooth name of the scale.</summary>
    public string Name => Scale.Name;

    /// <summary>The connection state and the signal strength, as text.</summary>
    public string Details => Scale.Rssi is { } rssi ? $"{Status}, {rssi} dBm" : Status.ToString();

    /// <summary>Connects to the scale.</summary>
    public RelayCommand ConnectCommand { get; }

    /// <summary>Opens the screen of the connected scale.</summary>
    public RelayCommand OpenCommand { get; }

    /// <summary>Disconnects the scale.</summary>
    public RelayCommand DisconnectCommand { get; }
}
