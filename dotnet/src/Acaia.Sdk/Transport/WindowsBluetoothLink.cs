#if WINDOWS
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace Acaia.Sdk.Transport;

/// <summary>
/// A link to one scale over Bluetooth Low Energy, with the Windows Runtime GATT API.
/// </summary>
/// <remarks>
/// Opening the link finds which service of the protocol the scale offers, subscribes to its
/// notifications, and writes the descriptor that enables them. Only when that write succeeds does
/// the link count as open. Writes are sent one at a time. Closing the link unsubscribes from every
/// event and disposes the GATT objects and the device.
/// </remarks>
internal sealed class WindowsBluetoothLink : IScaleLink
{
    private readonly ulong address;
    private readonly ILogger log;
    private readonly Channel<byte[]> incoming = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleWriter = true });

    /// <summary>Sends one write at a time.</summary>
    private readonly SemaphoreSlim writeGate = new(1, 1);

    /// <summary>Guards the Windows objects below and <see cref="closed"/>.</summary>
    private readonly Lock state = new();

    private BluetoothLEDevice? device;
    private GattSession? session;
    private GattDeviceService? service;
    private GattCharacteristic? notifyCharacteristic;
    private GattCharacteristic? writeCharacteristic;
    private GattWriteOption writeOption = GattWriteOption.WriteWithoutResponse;
    private bool opened;
    private bool closed;

    /// <summary>Creates a link that is not open yet.</summary>
    /// <param name="address">The Bluetooth address of the scale.</param>
    /// <param name="log">Receives the link's log messages.</param>
    public WindowsBluetoothLink(ulong address, ILogger log)
    {
        this.address = address;
        this.log = log;
    }

    /// <inheritdoc/>
    public ChannelReader<byte[]> Incoming => incoming.Reader;

    /// <summary>Connects, finds the service of the protocol, and enables notifications.</summary>
    /// <param name="connected">Called once the connection is made, possibly on another thread.</param>
    /// <param name="cancellationToken">Ends the attempt.</param>
    /// <exception cref="AcaiaException">When the scale cannot be reached or is not a supported scale.</exception>
    public async Task OpenAsync(Action connected, CancellationToken cancellationToken)
    {
        var found = await BluetoothLEDevice.FromBluetoothAddressAsync(address).AsTask(cancellationToken).ConfigureAwait(false)
            ?? throw new AcaiaException(AcaiaErrorKind.ScaleNotFound);
        Keep(() => device = found, found);
        found.ConnectionStatusChanged += OnConnectionStatusChanged;
        // Windows connects during service discovery. Report the connection as soon as it is made.
        void OnConnected(BluetoothLEDevice sender, object args)
        {
            if (sender.ConnectionStatus == BluetoothConnectionStatus.Connected)
            {
                connected();
            }
        }
        found.ConnectionStatusChanged += OnConnected;
        try
        {
            OnConnected(found, EventArgs.Empty);
            await OpenServiceAsync(found, connected, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            found.ConnectionStatusChanged -= OnConnected;
        }
    }

    /// <summary>Finds the service of the protocol on a device, and enables notifications.</summary>
    private async Task OpenServiceAsync(BluetoothLEDevice found, Action connected, CancellationToken cancellationToken)
    {
        var (match, gattService) = await FindServiceAsync(found, cancellationToken).ConfigureAwait(false);
        // The services were read, so the connection is up even if Windows did not report it.
        connected();
        // Keep the connection up while the link is open, instead of letting Windows drop it when idle.
        var gattSession = gattService.Session;
        Keep(() => session = gattSession, gattSession);
        gattSession.MaintainConnection = true;
        var notify = await CharacteristicAsync(gattService, match.Notify, cancellationToken).ConfigureAwait(false);
        var write = match.SharesCharacteristic
            ? notify
            : await CharacteristicAsync(gattService, match.Write, cancellationToken).ConfigureAwait(false);
        Keep(() =>
        {
            notifyCharacteristic = notify;
            writeCharacteristic = write;
        });
        writeOption = write.CharacteristicProperties.HasFlag(GattCharacteristicProperties.WriteWithoutResponse)
            ? GattWriteOption.WriteWithoutResponse
            : GattWriteOption.WriteWithResponse;
        await EnableNotificationsAsync(notify, cancellationToken).ConfigureAwait(false);
        Keep(() => opened = true);
        log.LogInformation("link to {Address:X12} is open on service {Service}", address, match.Service);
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
    public Task CloseAsync()
    {
        BluetoothLEDevice? closingDevice;
        GattSession? closingSession;
        GattDeviceService? closingService;
        GattCharacteristic? closingNotify;
        lock (state)
        {
            if (closed)
            {
                return Task.CompletedTask;
            }
            closed = true;
            (closingDevice, closingSession, closingService, closingNotify) = (device, session, service, notifyCharacteristic);
            (device, session, service, notifyCharacteristic, writeCharacteristic) = (null, null, null, null, null);
        }
        if (closingNotify is not null)
        {
            closingNotify.ValueChanged -= OnValueChanged;
        }
        if (closingDevice is not null)
        {
            closingDevice.ConnectionStatusChanged -= OnConnectionStatusChanged;
        }
        Release("session", () => ReleaseSession(closingSession));
        Release("service", () => closingService?.Dispose());
        Release("device", () => closingDevice?.Dispose());
        incoming.Writer.TryComplete();
        log.LogInformation("link to {Address:X12} is closed", address);
        return Task.CompletedTask;
    }

    /// <summary>Finds the first service of the table that the scale offers, and disposes the others.</summary>
    private async Task<(ScaleService Match, GattDeviceService Service)> FindServiceAsync(
        BluetoothLEDevice found,
        CancellationToken cancellationToken)
    {
        var result = await found.GetGattServicesAsync(BluetoothCacheMode.Uncached).AsTask(cancellationToken).ConfigureAwait(false);
        Check(result.Status, "service discovery");
        var offered = result.Services;
        var match = BluetoothProfile.Service(offered.Select(offer => offer.Uuid));
        var chosen = match is null ? null : offered.First(offer => offer.Uuid == match.Service);
        foreach (var other in offered.Where(offer => !ReferenceEquals(offer, chosen)))
        {
            other.Dispose();
        }
        if (match is null || chosen is null)
        {
            log.LogError("{Address:X12} offers no service of the protocol", address);
            throw new AcaiaException(AcaiaErrorKind.ServiceNotFound);
        }
        Keep(() => service = chosen, chosen);
        return (match, chosen);
    }

    /// <summary>Finds one characteristic of the service.</summary>
    private async Task<GattCharacteristic> CharacteristicAsync(GattDeviceService gattService, Guid uuid, CancellationToken cancellationToken)
    {
        var result = await gattService.GetCharacteristicsForUuidAsync(uuid, BluetoothCacheMode.Uncached)
            .AsTask(cancellationToken).ConfigureAwait(false);
        Check(result.Status, "characteristic discovery");
        if (result.Characteristics.Count == 0)
        {
            log.LogError("{Address:X12} lacks the characteristic {Characteristic}", address, uuid);
            throw new AcaiaException(AcaiaErrorKind.ServiceNotFound);
        }
        return result.Characteristics[0];
    }

    /// <summary>Subscribes to the notifications, then enables them on the scale by writing its configuration descriptor.</summary>
    private async Task EnableNotificationsAsync(GattCharacteristic notify, CancellationToken cancellationToken)
    {
        var properties = notify.CharacteristicProperties;
        GattClientCharacteristicConfigurationDescriptorValue value;
        if (properties.HasFlag(GattCharacteristicProperties.Notify))
        {
            value = GattClientCharacteristicConfigurationDescriptorValue.Notify;
        }
        else if (properties.HasFlag(GattCharacteristicProperties.Indicate))
        {
            value = GattClientCharacteristicConfigurationDescriptorValue.Indicate;
        }
        else
        {
            log.LogError("the characteristic of {Address:X12} does not notify", address);
            throw new AcaiaException(AcaiaErrorKind.ServiceNotFound);
        }
        // Subscribe first, so that no notification sent right after the descriptor write is missed.
        notify.ValueChanged += OnValueChanged;
        var status = await notify.WriteClientCharacteristicConfigurationDescriptorAsync(value)
            .AsTask(cancellationToken).ConfigureAwait(false);
        Check(status, "enabling notifications");
    }

    /// <summary>Writes one command frame and checks the result.</summary>
    private async Task WriteValueAsync(byte[] bytes, CancellationToken cancellationToken)
    {
        var characteristic = Read(() => writeCharacteristic) ?? throw new AcaiaException(AcaiaErrorKind.NotConnected);
        GattWriteResult result;
        try
        {
            result = await characteristic.WriteValueWithResultAsync(bytes.AsBuffer(), writeOption)
                .AsTask(cancellationToken).ConfigureAwait(false);
        }
        catch (ObjectDisposedException error)
        {
            // The link closed while the write was being sent.
            throw new AcaiaException(AcaiaErrorKind.NotConnected, error);
        }
        if (result.Status != GattCommunicationStatus.Success)
        {
            log.LogError("write to {Address:X12} failed: {Status}, protocol error {ProtocolError}", address, result.Status, result.ProtocolError);
            throw new AcaiaException(AcaiaErrorKind.ConnectionLost);
        }
    }

    /// <summary>Passes on the bytes of one notification.</summary>
    private void OnValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args) =>
        // The channel has no limit, so writing fails only after the link closed. The bytes are then of no use.
        incoming.Writer.TryWrite(args.CharacteristicValue.ToArray());

    /// <summary>Ends the incoming notifications when an open link drops, which ends the session.</summary>
    private void OnConnectionStatusChanged(BluetoothLEDevice sender, object args)
    {
        if (sender.ConnectionStatus != BluetoothConnectionStatus.Disconnected || !Read(() => opened))
        {
            return;
        }
        log.LogError("connection to {Address:X12} dropped", address);
        incoming.Writer.TryComplete();
    }

    /// <summary>Throws for a GATT status other than success.</summary>
    private void Check(GattCommunicationStatus status, string step)
    {
        if (status == GattCommunicationStatus.Success)
        {
            return;
        }
        log.LogError("{Step} on {Address:X12} failed: {Status}", step, address, status);
        throw status == GattCommunicationStatus.AccessDenied
            ? new AcaiaException(BluetoothIssue.Unauthorized)
            : new AcaiaException(AcaiaErrorKind.ConnectionFailed);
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
        Release("object", () => owned?.Dispose());
        throw new AcaiaException(AcaiaErrorKind.NotConnected);
    }

    /// <summary>Reads a field under the lock.</summary>
    private T Read<T>(Func<T> read)
    {
        lock (state)
        {
            return read();
        }
    }

    /// <summary>Lets Windows drop the connection, and frees the session.</summary>
    private static void ReleaseSession(GattSession? gattSession)
    {
        if (gattSession is null)
        {
            return;
        }
        gattSession.MaintainConnection = false;
        gattSession.Dispose();
    }

    /// <summary>Frees one Windows object, and logs a failure to free it.</summary>
    private void Release(string what, Action release)
    {
        try
        {
            release();
        }
        catch (Exception error)
        {
            log.LogError(error, "releasing the {What} of {Address:X12} failed", what, address);
        }
    }
}
#endif
