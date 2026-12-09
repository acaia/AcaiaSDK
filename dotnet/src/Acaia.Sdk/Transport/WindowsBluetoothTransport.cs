#if WINDOWS
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Radios;

namespace Acaia.Sdk.Transport;

/// <summary>
/// Reaches scales over Bluetooth Low Energy with the Windows Runtime Bluetooth API.
/// </summary>
/// <remarks>
/// A scan runs a <see cref="BluetoothLEAdvertisementWatcher"/> in active mode, so that it also
/// receives the scan responses, which is where many scales put their name. Each scan remembers the
/// names of the supported scales it has seen, because most advertisements carry no name.
/// </remarks>
internal sealed class WindowsBluetoothTransport : IScaleTransport
{
    /// <summary>The most discoveries a scan keeps for a consumer that reads slowly.</summary>
    private const int DiscoveryBufferSize = 64;

    /// <summary>
    /// How many times a scan starts its watcher again after Windows stopped it without an error.
    /// Beyond that, the scan ends.
    /// </summary>
    private const int MaxWatcherRestarts = 3;

    private readonly Func<string, bool> isSupportedName;
    private readonly ILogger log;

    /// <summary>Creates the transport.</summary>
    /// <param name="isSupportedName">Whether an advertised name belongs to a supported scale.</param>
    /// <param name="log">Receives the transport's log messages.</param>
    public WindowsBluetoothTransport(Func<string, bool> isSupportedName, ILogger log)
    {
        this.isSupportedName = isSupportedName;
        this.log = log;
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<TransportDiscovery> ScanAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await WindowsBluetoothErrors.EnsureAvailableAsync(cancellationToken).ConfigureAwait(false);
        var found = Channel.CreateBounded<TransportDiscovery>(new BoundedChannelOptions(DiscoveryBufferSize)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });
        var names = new AdvertisedNames(isSupportedName);
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        var state = new ScanState();
        void OnReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
        {
            if (names.Resolve(args.BluetoothAddress, args.Advertisement.LocalName) is { } name)
            {
                found.Writer.TryWrite(new TransportDiscovery(args.BluetoothAddress, name, args.RawSignalStrengthInDBm));
            }
        }
        void OnStopped(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementWatcherStoppedEventArgs args)
        {
            if (args.Error == BluetoothError.Success && !state.StopRequested && state.Restarts < MaxWatcherRestarts)
            {
                // Windows stopped the watcher without being asked and without an error. The scan
                // runs until its consumer stops it, so the watcher starts again.
                state.Restarts++;
                log.LogWarning("Windows stopped the Bluetooth scan, starting it again");
                RestartWatcher(sender, found.Writer);
                return;
            }
            if (args.Error == BluetoothError.Success && !state.StopRequested)
            {
                log.LogError("Windows stopped the Bluetooth scan {Count} times, ending it", state.Restarts + 1);
            }
            found.Writer.TryComplete(ScanError(args.Error));
        }
        watcher.Received += OnReceived;
        watcher.Stopped += OnStopped;
        try
        {
            StartWatcher(watcher);
            await foreach (var discovery in found.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return discovery;
            }
        }
        finally
        {
            state.StopRequested = true;
            watcher.Received -= OnReceived;
            watcher.Stopped -= OnStopped;
            StopWatcher(watcher);
        }
    }

    /// <summary>Starts a watcher again, and ends the scan when it cannot start.</summary>
    private void RestartWatcher(BluetoothLEAdvertisementWatcher watcher, ChannelWriter<TransportDiscovery> found)
    {
        try
        {
            watcher.Start();
        }
        catch (Exception error)
        {
            log.LogError(error, "the Bluetooth scan did not start again");
            found.TryComplete(WindowsBluetoothErrors.Translate(error));
        }
    }

    /// <summary>The state of one scan that its event handlers share.</summary>
    private sealed class ScanState
    {
        private volatile bool stopRequested;

        /// <summary>Whether the consumer has stopped the scan.</summary>
        public bool StopRequested
        {
            get => stopRequested;
            set => stopRequested = value;
        }

        /// <summary>How many times the watcher was started again. Changed by the Stopped handler only.</summary>
        public int Restarts { get; set; }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// A failed attempt is closed and followed by another one, as <see cref="BluetoothProfile.ConnectAttempts"/>
    /// describes.
    /// </remarks>
    public async Task<IScaleLink> ConnectAsync(ulong id, CancellationToken cancellationToken)
    {
        await WindowsBluetoothErrors.EnsureAvailableAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ConnectionAttempts.RunAsync(
                (token, connected) => OpenAsync(id, connected, token),
                BluetoothProfile.ConnectAttempts,
                TimeProvider.System,
                log,
                cancellationToken).ConfigureAwait(false);
        }
        catch (AcaiaException error)
        {
            log.LogError(error, "opening the link to {Address:X12} failed", id);
            throw;
        }
    }

    /// <summary>Makes one attempt to open a link. A failed attempt returns only once its link is closed.</summary>
    private async Task<IScaleLink> OpenAsync(ulong id, Action connected, CancellationToken cancellationToken)
    {
        var link = new WindowsBluetoothLink(id, log);
        var opening = link.OpenAsync(connected, cancellationToken);
        try
        {
            // WaitAsync gives up on an operation that Windows does not stop when it is cancelled.
            await opening.WaitAsync(cancellationToken).ConfigureAwait(false);
            return link;
        }
        catch (Exception error)
        {
            // Closing the link also disposes what the abandoned operation opens later.
            await link.CloseAsync().ConfigureAwait(false);
            ObserveAbandoned(opening);
            if (error is OperationCanceledException)
            {
                throw;
            }
            throw WindowsBluetoothErrors.Translate(error);
        }
    }

    /// <summary>Logs the failure of an operation that was given up on, so that it is not left unobserved.</summary>
    private void ObserveAbandoned(Task opening) =>
        _ = opening.ContinueWith(
            task => log.LogDebug(task.Exception, "an abandoned connection attempt ended"),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    /// <summary>Starts a watcher, and reports a refusal as an <see cref="AcaiaException"/>.</summary>
    private void StartWatcher(BluetoothLEAdvertisementWatcher watcher)
    {
        try
        {
            watcher.Start();
            log.LogInformation("Bluetooth scan started");
        }
        catch (Exception error)
        {
            log.LogError(error, "the Bluetooth scan did not start");
            throw WindowsBluetoothErrors.Translate(error);
        }
    }

    /// <summary>Stops a watcher that is still running, and logs a failure to stop it.</summary>
    private void StopWatcher(BluetoothLEAdvertisementWatcher watcher)
    {
        try
        {
            if (watcher.Status is BluetoothLEAdvertisementWatcherStatus.Started or BluetoothLEAdvertisementWatcherStatus.Created)
            {
                watcher.Stop();
            }
            log.LogInformation("Bluetooth scan stopped");
        }
        catch (Exception error)
        {
            log.LogError(error, "stopping the Bluetooth scan failed");
        }
    }

    /// <summary>The error a scan ends with when Windows stops its watcher, or <see langword="null"/> for a requested stop.</summary>
    private AcaiaException? ScanError(BluetoothError error)
    {
        if (error == BluetoothError.Success)
        {
            return null;
        }
        log.LogError("Windows stopped the Bluetooth scan: {Error}", error);
        return WindowsBluetoothErrors.FromBluetoothError(error);
    }
}

/// <summary>Converts the errors of the Windows Bluetooth API to <see cref="AcaiaException"/>.</summary>
internal static class WindowsBluetoothErrors
{
    /// <summary>Checks that the computer has a Bluetooth Low Energy adapter and that its radio is on.</summary>
    /// <exception cref="AcaiaException">With <see cref="AcaiaErrorKind.BluetoothUnavailable"/> when it cannot be used.</exception>
    public static async Task EnsureAvailableAsync(CancellationToken cancellationToken)
    {
        BluetoothAdapter? adapter;
        Radio? radio;
        try
        {
            adapter = await BluetoothAdapter.GetDefaultAsync().AsTask(cancellationToken).ConfigureAwait(false);
            radio = adapter is null ? null : await adapter.GetRadioAsync().AsTask(cancellationToken).ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException error)
        {
            throw new AcaiaException(BluetoothIssue.Unauthorized, error);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // For example the Bluetooth service of Windows is not running.
            throw new AcaiaException(BluetoothIssue.Unsupported, error);
        }
        if (adapter is null || !adapter.IsLowEnergySupported || !adapter.IsCentralRoleSupported || radio is null)
        {
            throw new AcaiaException(BluetoothIssue.Unsupported);
        }
        if (radio.State != RadioState.On)
        {
            throw new AcaiaException(BluetoothIssue.PoweredOff);
        }
    }

    /// <summary>Converts an error that Windows reported while scanning or connecting.</summary>
    public static AcaiaException FromBluetoothError(BluetoothError error) => error switch
    {
        BluetoothError.RadioNotAvailable => new AcaiaException(BluetoothIssue.PoweredOff),
        BluetoothError.DisabledByPolicy or BluetoothError.DisabledByUser or BluetoothError.ConsentRequired =>
            new AcaiaException(BluetoothIssue.Unauthorized),
        BluetoothError.NotSupported or BluetoothError.TransportNotSupported => new AcaiaException(BluetoothIssue.Unsupported),
        _ => new AcaiaException(AcaiaErrorKind.ConnectionFailed),
    };

    /// <summary>Converts an exception of the Windows API. An <see cref="AcaiaException"/> is kept as it is.</summary>
    public static AcaiaException Translate(Exception error) => error switch
    {
        AcaiaException acaia => acaia,
        UnauthorizedAccessException => new AcaiaException(BluetoothIssue.Unauthorized, error),
        _ => new AcaiaException(AcaiaErrorKind.ConnectionFailed, error),
    };
}
#endif
