#if !WINDOWS
using System.Runtime.Versioning;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Tmds.DBus.Protocol;

namespace Acaia.Sdk.Transport;

/// <summary>A link to one scale over Bluetooth Low Energy, through BlueZ on the system D-Bus.</summary>
/// <remarks>
/// Opening the link connects the device, waits until BlueZ has resolved its services, finds the
/// service of the protocol, and starts the notifications, which arrive as changes of the
/// <c>Value</c> property of the characteristic. Only then does the link count as open. Writes are
/// sent one at a time. The link ends its incoming notifications when the device disconnects or is
/// removed, when BlueZ leaves the bus, or when the connection to the bus ends. Closing the link
/// ends its notifications at once, and asks BlueZ
/// to disconnect the device without waiting for the answer, which takes BlueZ about two seconds.
/// The connection to the bus closes once the answer arrives, and a new link to the same scale
/// waits for it, through <see cref="PendingDisconnects"/>.
/// </remarks>
[SupportedOSPlatform("linux")]
internal sealed class LinuxBluetoothLink : IScaleLink
{
    /// <summary>The longest time to wait for BlueZ to disconnect the device when the link closes.</summary>
    private static readonly TimeSpan DisconnectTimeout = TimeSpan.FromSeconds(5);

    private readonly ulong address;
    private readonly PendingDisconnects disconnects;
    private readonly ILogger log;
    private readonly Channel<byte[]> incoming = Channel.CreateUnbounded<byte[]>();

    /// <summary>Completes when BlueZ has resolved the services of the device, or fails when the attempt cannot go on.</summary>
    private readonly TaskCompletionSource servicesResolved = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Sends one write at a time.</summary>
    private readonly SemaphoreSlim writeGate = new(1, 1);

    /// <summary>Guards the fields below.</summary>
    private readonly Lock state = new();

    private IBlueZBus? bus;
    private List<IDisposable> subscriptions = [];
    private string? device;
    private BlueZGattPaths? gatt;
    private bool opened;
    private bool closed;

    /// <summary>Creates a link that is not open yet.</summary>
    /// <param name="address">The Bluetooth address of the scale.</param>
    /// <param name="disconnects">Records the disconnection when the link closes.</param>
    /// <param name="log">Receives the link's log messages.</param>
    public LinuxBluetoothLink(ulong address, PendingDisconnects disconnects, ILogger log)
    {
        this.address = address;
        this.disconnects = disconnects;
        this.log = log;
        // The opening attempt reads the failure when it waits. When it no longer waits, for example
        // after the link closed, the failure has no reader and is marked as observed here.
        _ = servicesResolved.Task.ContinueWith(
            static task => task.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <inheritdoc/>
    public ChannelReader<byte[]> Incoming => incoming.Reader;

    /// <summary>Connects, finds the service of the protocol, and starts the notifications.</summary>
    /// <param name="openBus">Opens a connection to the bus.</param>
    /// <param name="connected">Called once the device is connected.</param>
    /// <param name="cancellationToken">Ends the attempt.</param>
    /// <exception cref="AcaiaException">When the scale cannot be reached or is not a supported scale.</exception>
    public async Task OpenAsync(Func<CancellationToken, Task<IBlueZBus>> openBus, Action connected, CancellationToken cancellationToken)
    {
        var opening = await openBus(cancellationToken).ConfigureAwait(false);
        Keep(() => bus = opening, opening);
        var objects = await BlueZCalls.WaitAsync(opening.GetManagedObjectsAsync(), log, cancellationToken).ConfigureAwait(false);
        var adapter = BlueZObjects.PoweredAdapter(objects);
        var path = BlueZObjects.Device(objects, adapter, address);
        Keep(() => device = path);
        await WatchAsync(opening, path, cancellationToken).ConfigureAwait(false);
        _ = opening.Closed.ContinueWith(
            OnBusClosed,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        await ConnectDeviceAsync(opening, path, cancellationToken).ConfigureAwait(false);
        connected();
        await WaitForServicesAsync(opening, path, cancellationToken).ConfigureAwait(false);
        var resolved = await BlueZCalls.WaitAsync(opening.GetManagedObjectsAsync(), log, cancellationToken).ConfigureAwait(false);
        var paths = BlueZObjects.Gatt(resolved, path);
        Keep(() => gatt = paths);
        await BlueZCalls.WaitAsync(opening.StartNotifyAsync(paths.Notify), log, cancellationToken).ConfigureAwait(false);
        Keep(() => opened = true);
        log.LogInformation("link to {Address:X12} is open on service {Service}, writing with type {WriteType}", address, paths.Match.Service, paths.WriteType);
    }

    /// <inheritdoc/>
    public async Task WriteAsync(byte[] bytes, CancellationToken cancellationToken)
    {
        await writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await WriteValueAsync(bytes, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            writeGate.Release();
        }
    }

    /// <inheritdoc/>
    /// <remarks>Returns without waiting for BlueZ to disconnect the device.</remarks>
    public Task CloseAsync()
    {
        IBlueZBus? closingBus;
        List<IDisposable> closingSubscriptions;
        string? closingDevice;
        lock (state)
        {
            if (closed)
            {
                return Task.CompletedTask;
            }
            closed = true;
            (closingBus, closingSubscriptions, closingDevice) = (bus, subscriptions, device);
            (bus, subscriptions, gatt) = (null, [], null);
        }
        servicesResolved.TrySetException(new AcaiaException(AcaiaErrorKind.NotConnected));
        closingSubscriptions.ForEach(ending => ending.Dispose());
        incoming.Writer.TryComplete();
        if (closingBus is not null)
        {
            disconnects.Add(address, FinishAsync(closingBus, closingDevice));
        }
        log.LogInformation("link to {Address:X12} is closed", address);
        return Task.CompletedTask;
    }

    /// <summary>Subscribes to the changes of the device and its characteristics, to its removal, and to the end of BlueZ.</summary>
    private async Task WatchAsync(IBlueZBus opening, string path, CancellationToken cancellationToken)
    {
        var watching = await BlueZCalls.WaitAsync(opening.WatchPropertiesChangedAsync(path, OnPropertiesChanged), log, cancellationToken)
            .ConfigureAwait(false);
        Keep(() => subscriptions.Add(watching), watching);
        var removals = await BlueZCalls.WaitAsync(opening.WatchInterfacesRemovedAsync(OnRemoved), log, cancellationToken).ConfigureAwait(false);
        Keep(() => subscriptions.Add(removals), removals);
        var lost = await BlueZCalls.WaitAsync(opening.WatchServiceLostAsync(OnServiceLost), log, cancellationToken).ConfigureAwait(false);
        Keep(() => subscriptions.Add(lost), lost);
    }

    /// <summary>Connects the device. A device that is already connected is accepted.</summary>
    private async Task ConnectDeviceAsync(IBlueZBus opening, string path, CancellationToken cancellationToken)
    {
        log.LogInformation("connecting to {Address:X12}", address);
        try
        {
            await BlueZCalls.WaitAsync(opening.ConnectAsync(path), log, cancellationToken).ConfigureAwait(false);
        }
        catch (DBusErrorReplyException error) when (BlueZErrors.IsReply(error, BlueZErrors.AlreadyConnected))
        {
            log.LogInformation("{Address:X12} was already connected", address);
        }
    }

    /// <summary>Waits until BlueZ has resolved the services of the device.</summary>
    private async Task WaitForServicesAsync(IBlueZBus opening, string path, CancellationToken cancellationToken)
    {
        // The subscription started before the connection, so a later change is not missed.
        // The services may have been resolved before it, for example when the device was already connected.
        var objects = await BlueZCalls.WaitAsync(opening.GetManagedObjectsAsync(), log, cancellationToken).ConfigureAwait(false);
        var current = objects.FirstOrDefault(item => item.Path == path)?.Interface(BlueZNames.Device);
        if (current is not null && BlueZProperties.Bool(current, "ServicesResolved") == true)
        {
            return;
        }
        await servicesResolved.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes one command frame.</summary>
    private async Task WriteValueAsync(byte[] bytes, CancellationToken cancellationToken)
    {
        var (writingBus, paths) = Read(() => (bus, gatt));
        if (writingBus is null || paths is null)
        {
            throw new AcaiaException(AcaiaErrorKind.NotConnected);
        }
        try
        {
            await BlueZCalls.WaitAsync(writingBus.WriteValueAsync(paths.Write, bytes, paths.WriteType), log, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception error) when (error is DBusConnectionException or ObjectDisposedException)
        {
            // The link closed while the write was being sent.
            throw new AcaiaException(AcaiaErrorKind.NotConnected, error);
        }
        catch (DBusErrorReplyException error)
        {
            log.LogError(error, "write to {Address:X12} failed", address);
            throw new AcaiaException(AcaiaErrorKind.ConnectionLost, error);
        }
    }

    /// <summary>Follows the device and the notifications.</summary>
    private void OnPropertiesChanged(BlueZPropertiesChange change)
    {
        var (path, paths, isOpen) = Read(() => (device, gatt, opened));
        if (change.Path == path && change.Interface == BlueZNames.Device)
        {
            OnDeviceChanged(change.Changed, isOpen);
        }
        else if (paths is not null && change.Path == paths.Notify && change.Interface == BlueZNames.GattCharacteristic
            && BlueZProperties.Bytes(change.Changed, "Value") is { } value)
        {
            // The channel has no limit, so writing fails only after the link closed. The bytes are then of no use.
            incoming.Writer.TryWrite(value);
        }
    }

    /// <summary>Treats the removal of the device, for example with its adapter, as a disconnection.</summary>
    private void OnRemoved(BlueZRemoval removal)
    {
        var (path, isOpen) = Read(() => (device, opened));
        if (removal.Path == path && removal.Interfaces.Contains(BlueZNames.Device))
        {
            log.LogWarning("BlueZ removed {Address:X12}", address);
            OnDisconnected(isOpen);
        }
    }

    /// <summary>Ends the link when BlueZ leaves the bus, which drops its connections.</summary>
    private void OnServiceLost()
    {
        if (Read(() => closed))
        {
            return;
        }
        log.LogError("BlueZ left the system bus, which ends the link to {Address:X12}", address);
        servicesResolved.TrySetException(new AcaiaException(BluetoothIssue.Unsupported));
        incoming.Writer.TryComplete();
    }

    /// <summary>Follows the connection and the services of the device.</summary>
    private void OnDeviceChanged(IReadOnlyDictionary<string, VariantValue> changed, bool isOpen)
    {
        if (BlueZProperties.Bool(changed, "ServicesResolved") == true)
        {
            servicesResolved.TrySetResult();
        }
        if (BlueZProperties.Bool(changed, "Connected") == false)
        {
            OnDisconnected(isOpen);
        }
    }

    /// <summary>Ends an open link, or fails an attempt to open one, when the device is gone.</summary>
    private void OnDisconnected(bool isOpen)
    {
        if (isOpen)
        {
            log.LogError("connection to {Address:X12} dropped", address);
            incoming.Writer.TryComplete();
            return;
        }
        log.LogWarning("{Address:X12} disconnected while the link was opening", address);
        servicesResolved.TrySetException(new AcaiaException(AcaiaErrorKind.ConnectionFailed));
    }

    /// <summary>Ends the link when its connection to the bus ends without being closed.</summary>
    private void OnBusClosed(Task<Exception?> closing)
    {
        if (Read(() => closed))
        {
            return;
        }
        var reason = closing.IsFaulted ? closing.Exception : closing.Result;
        log.LogError(reason, "the connection to the system bus ended, which ends the link to {Address:X12}", address);
        servicesResolved.TrySetException(new AcaiaException(BluetoothIssue.Unsupported, reason));
        incoming.Writer.TryComplete();
    }

    /// <summary>
    /// Disconnects the device, when it was found, and then closes the connection to the bus, which
    /// would otherwise drop the call before it is sent. Failures are logged; the task does not fail.
    /// </summary>
    private async Task FinishAsync(IBlueZBus closingBus, string? path)
    {
        if (path is not null)
        {
            try
            {
                await BlueZCalls.WaitAsync(closingBus.DisconnectAsync(path), DisconnectTimeout, log).ConfigureAwait(false);
                log.LogDebug("{Address:X12} is disconnected", address);
            }
            catch (Exception error)
            {
                log.LogWarning(error, "disconnecting {Address:X12} failed", address);
            }
        }
        closingBus.Dispose();
    }

    /// <summary>Stores what was opened, unless the link was closed meanwhile. Then the object is disposed.</summary>
    /// <param name="store">Stores the object in its field.</param>
    /// <param name="owned">The object to dispose when the link is already closed.</param>
    private void Keep(Action store, IDisposable? owned = null)
    {
        lock (state)
        {
            if (!closed)
            {
                store();
                return;
            }
        }
        owned?.Dispose();
        throw new AcaiaException(AcaiaErrorKind.NotConnected);
    }

    /// <summary>Reads fields under the lock.</summary>
    private T Read<T>(Func<T> read)
    {
        lock (state)
        {
            return read();
        }
    }
}
#endif
