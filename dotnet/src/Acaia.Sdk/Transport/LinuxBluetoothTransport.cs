#if !WINDOWS
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Tmds.DBus.Protocol;

namespace Acaia.Sdk.Transport;

/// <summary>
/// Reaches scales over Bluetooth Low Energy through BlueZ, the Bluetooth service of Linux, on the
/// system D-Bus.
/// </summary>
/// <remarks>
/// Each scan and each link has its own connection to the bus. A scan reports the devices BlueZ
/// already knows when it starts, because BlueZ does not announce them again, and then the devices
/// it adds and the changes of their name and signal strength. BlueZ ends the discovery of a
/// connection when the connection closes, so a scan that ends always stops its discovery. A scan
/// ends with an error when the adapter is switched off or removed, when its discovery stops
/// unasked, or when BlueZ leaves the bus.
/// </remarks>
[SupportedOSPlatform("linux")]
internal sealed class LinuxBluetoothTransport : IScaleTransport
{
    /// <summary>The longest time to wait for BlueZ to stop a discovery.</summary>
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);

    private readonly Func<CancellationToken, Task<IBlueZBus>> openBus;
    private readonly Func<string, bool> isSupportedName;
    private readonly ILogger log;
    private readonly ConnectionAttemptPolicy attempts;
    private readonly TimeProvider time;
    private readonly PendingDisconnects disconnects;

    /// <summary>Creates the transport on the system bus.</summary>
    /// <param name="isSupportedName">Whether an advertised name belongs to a supported scale.</param>
    /// <param name="log">Receives the transport's log messages.</param>
    /// <param name="systemBusAddress">The address of the system bus, or <see langword="null"/> for the usual one.</param>
    public LinuxBluetoothTransport(Func<string, bool> isSupportedName, ILogger log, string? systemBusAddress = null)
        : this(token => DBusBlueZBus.OpenAsync(systemBusAddress, log, token), isSupportedName, log, BluetoothProfile.ConnectAttempts, TimeProvider.System)
    {
    }

    /// <summary>Creates the transport on a given bus, for tests.</summary>
    /// <param name="openBus">Opens a connection to the bus.</param>
    /// <param name="isSupportedName">Whether an advertised name belongs to a supported scale.</param>
    /// <param name="log">Receives the transport's log messages.</param>
    /// <param name="attempts">The attempts to open a link.</param>
    /// <param name="time">The source of time for the attempts.</param>
    internal LinuxBluetoothTransport(
        Func<CancellationToken, Task<IBlueZBus>> openBus,
        Func<string, bool> isSupportedName,
        ILogger log,
        ConnectionAttemptPolicy attempts,
        TimeProvider time)
    {
        this.openBus = openBus;
        this.isSupportedName = isSupportedName;
        this.log = log;
        this.attempts = attempts;
        this.time = time;
        disconnects = new PendingDisconnects(log);
    }

    /// <summary>The discovery filter: Low Energy only, without duplicate detection of advertisement data.</summary>
    /// <remarks>
    /// <c>DuplicateData</c> makes BlueZ report the advertisement data of a device each time it is
    /// received, which the scan ignores. It does not make BlueZ report the signal strength more
    /// often: BlueZ reports a new value only when it differs by 8 dBm or more from the last one it
    /// reported. A scale that does not move may therefore be reported only once or twice in a scan.
    /// </remarks>
    internal static IReadOnlyDictionary<string, VariantValue> DiscoveryFilter { get; } = new Dictionary<string, VariantValue>
    {
        ["Transport"] = VariantValue.String("le"),
        ["DuplicateData"] = VariantValue.Bool(true),
    };

    /// <inheritdoc/>
    public async IAsyncEnumerable<TransportDiscovery> ScanAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var scan = await StartScanAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await foreach (var discovery in scan.Found.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return discovery;
            }
        }
        finally
        {
            await StopScanAsync(scan).ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// A failed attempt is closed and followed by another one, as <see cref="BluetoothProfile.ConnectAttempts"/>
    /// describes. An attempt first waits for a link to the same scale that was closed just before
    /// to finish disconnecting, within the time limits of the attempts.
    /// </remarks>
    public async Task<IScaleLink> ConnectAsync(ulong id, CancellationToken cancellationToken)
    {
        try
        {
            return await ConnectionAttempts.RunAsync(
                (token, connected) => OpenAsync(id, connected, token),
                attempts,
                time,
                log,
                cancellationToken).ConfigureAwait(false);
        }
        catch (AcaiaException error)
        {
            log.LogError(error, "opening the link to {Address:X12} failed", id);
            throw;
        }
    }

    /// <summary>Makes one attempt to open a link. A failed attempt returns once its link is closed.</summary>
    private async Task<IScaleLink> OpenAsync(ulong id, Action connected, CancellationToken cancellationToken)
    {
        // Connecting while BlueZ still disconnects the scale would end the new link when the
        // disconnection completes.
        await disconnects.WaitAsync(id, cancellationToken).ConfigureAwait(false);
        var link = new LinuxBluetoothLink(id, disconnects, log);
        try
        {
            await link.OpenAsync(openBus, connected, cancellationToken).ConfigureAwait(false);
            return link;
        }
        catch (Exception error)
        {
            await link.CloseAsync().ConfigureAwait(false);
            if (error is OperationCanceledException)
            {
                throw;
            }
            throw BlueZErrors.Translate(error);
        }
    }

    /// <summary>Connects to the bus, subscribes to the changes, reports the known devices, and starts the discovery.</summary>
    private async Task<BlueZScan> StartScanAsync(CancellationToken cancellationToken)
    {
        IBlueZBus bus;
        try
        {
            bus = await openBus(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            log.LogError(error, "the Bluetooth scan cannot reach BlueZ");
            throw BlueZErrors.Translate(error);
        }
        var scan = new BlueZScan(bus, log);
        try
        {
            await SubscribeAsync(scan, cancellationToken).ConfigureAwait(false);
            var objects = await BlueZCalls.WaitAsync(bus.GetManagedObjectsAsync(), log, cancellationToken).ConfigureAwait(false);
            var adapter = BlueZObjects.PoweredAdapter(objects);
            scan.Begin(adapter, new BlueZDiscoveries(adapter, isSupportedName), objects);
            await BlueZCalls.WaitAsync(bus.SetDiscoveryFilterAsync(adapter, DiscoveryFilter), log, cancellationToken).ConfigureAwait(false);
            await BlueZCalls.WaitAsync(bus.StartDiscoveryAsync(adapter), log, cancellationToken).ConfigureAwait(false);
            scan.DiscoveryStarted();
            log.LogInformation("Bluetooth scan started on {Adapter}", adapter);
            return scan;
        }
        catch (Exception error)
        {
            scan.Dispose();
            if (error is OperationCanceledException)
            {
                throw;
            }
            log.LogError(error, "the Bluetooth scan did not start");
            throw BlueZErrors.Translate(error);
        }
    }

    /// <summary>
    /// Subscribes to the devices BlueZ adds and removes, to the changes below its root, to the end
    /// of BlueZ, and to the end of the bus. The adapter is not known yet, so the scan filters.
    /// </summary>
    private async Task SubscribeAsync(BlueZScan scan, CancellationToken cancellationToken)
    {
        var bus = scan.Bus;
        scan.Keep(await BlueZCalls.WaitAsync(bus.WatchServiceLostAsync(scan.OnServiceLost), log, cancellationToken).ConfigureAwait(false));
        scan.Keep(await BlueZCalls.WaitAsync(bus.WatchInterfacesAddedAsync(scan.OnAdded), log, cancellationToken).ConfigureAwait(false));
        scan.Keep(await BlueZCalls.WaitAsync(bus.WatchInterfacesRemovedAsync(scan.OnRemoved), log, cancellationToken).ConfigureAwait(false));
        scan.Keep(await BlueZCalls.WaitAsync(bus.WatchPropertiesChangedAsync(BlueZNames.Root, scan.OnChanged), log, cancellationToken)
            .ConfigureAwait(false));
        _ = bus.Closed.ContinueWith(
            scan.OnBusClosed,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>Stops the discovery and closes the connection to the bus. Failures are logged.</summary>
    private async Task StopScanAsync(BlueZScan scan)
    {
        scan.Stop();
        try
        {
            await BlueZCalls.WaitAsync(scan.Bus.StopDiscoveryAsync(scan.Adapter!), StopTimeout, log).ConfigureAwait(false);
            log.LogInformation("Bluetooth scan stopped");
        }
        catch (Exception error)
        {
            // Closing the connection below stops the discovery of this connection anyway.
            log.LogWarning(error, "stopping the Bluetooth scan failed");
        }
        scan.Dispose();
    }
}
#endif
