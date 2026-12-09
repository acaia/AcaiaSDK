#if !WINDOWS
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Tmds.DBus.Protocol;

namespace Acaia.Sdk.Transport;

/// <summary>A connection to the system bus that calls BlueZ, with Tmds.DBus.Protocol.</summary>
[SupportedOSPlatform("linux")]
internal sealed class DBusBlueZBus : IBlueZBus
{
    /// <summary>The bus name and interface of the bus itself.</summary>
    private const string BusDaemon = "org.freedesktop.DBus";

    private readonly DBusConnection connection;
    private readonly ILogger log;

    private DBusBlueZBus(DBusConnection connection, ILogger log)
    {
        this.connection = connection;
        this.log = log;
        Closed = connection.DisconnectedAsync();
    }

    /// <inheritdoc/>
    public Task<Exception?> Closed { get; }

    /// <summary>Connects to the system bus.</summary>
    /// <param name="address">
    /// The address of the bus, or <see langword="null"/> for the system bus, which
    /// <c>DBUS_SYSTEM_BUS_ADDRESS</c> can name.
    /// </param>
    /// <param name="log">Receives a message for each signal that cannot be read.</param>
    /// <param name="cancellationToken">Ends the attempt.</param>
    /// <returns>The connection.</returns>
    /// <exception cref="AcaiaException">With <see cref="AcaiaErrorKind.BluetoothUnavailable"/> when the bus cannot be reached.</exception>
    public static async Task<IBlueZBus> OpenAsync(string? address, ILogger log, CancellationToken cancellationToken)
    {
        var resolved = address ?? DBusAddress.System ?? throw new AcaiaException(BluetoothIssue.Unsupported);
        var connection = new DBusConnection(resolved);
        try
        {
            await connection.ConnectAsync().AsTask().WaitAsync(cancellationToken).ConfigureAwait(false);
            return new DBusBlueZBus(connection, log);
        }
        catch (Exception error)
        {
            connection.Dispose();
            if (error is OperationCanceledException)
            {
                throw;
            }
            log.LogError(error, "the system bus at {Address} cannot be reached", resolved);
            throw BlueZErrors.Translate(error);
        }
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<BlueZObject>> GetManagedObjectsAsync()
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(BlueZNames.Service, "/", BlueZNames.ObjectManager, "GetManagedObjects");
        return connection.CallMethodAsync(writer.CreateMessage(), static (message, _) => ReadObjects(message));
    }

    /// <inheritdoc/>
    public Task<IDisposable> WatchInterfacesAddedAsync(Action<BlueZObject> handler) =>
        WatchAsync(BlueZSignal(BlueZNames.ObjectManager, "InterfacesAdded"), ReadAddedObject, handler);

    /// <inheritdoc/>
    public Task<IDisposable> WatchInterfacesRemovedAsync(Action<BlueZRemoval> handler) =>
        WatchAsync(BlueZSignal(BlueZNames.ObjectManager, "InterfacesRemoved"), ReadRemoval, handler);

    /// <inheritdoc/>
    public Task<IDisposable> WatchServiceLostAsync(Action handler)
    {
        var rule = new MatchRule
        {
            Type = MessageType.Signal,
            Sender = BusDaemon,
            Path = "/org/freedesktop/DBus",
            Interface = BusDaemon,
            Member = "NameOwnerChanged",
            Arg0 = BlueZNames.Service,
        };
        // A change of owner that starts from an owner means that the BlueZ this connection used is gone.
        return WatchAsync(rule, ReadFormerOwner, formerOwner =>
        {
            if (formerOwner.Length > 0)
            {
                handler();
            }
        });
    }

    /// <inheritdoc/>
    public Task<IDisposable> WatchPropertiesChangedAsync(string pathNamespace, Action<BlueZPropertiesChange> handler)
    {
        var rule = BlueZSignal(BlueZNames.Properties, "PropertiesChanged");
        rule.PathNamespace = pathNamespace;
        return WatchAsync(rule, ReadChange, handler);
    }

    /// <inheritdoc/>
    public Task SetDiscoveryFilterAsync(string adapter, IReadOnlyDictionary<string, VariantValue> filter)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(BlueZNames.Service, adapter, BlueZNames.Adapter, "SetDiscoveryFilter", "a{sv}");
        writer.WriteDictionary(filter);
        return connection.CallMethodAsync(writer.CreateMessage());
    }

    /// <inheritdoc/>
    public Task StartDiscoveryAsync(string adapter) => Call(adapter, BlueZNames.Adapter, "StartDiscovery");

    /// <inheritdoc/>
    public Task StopDiscoveryAsync(string adapter) => Call(adapter, BlueZNames.Adapter, "StopDiscovery");

    /// <inheritdoc/>
    public Task ConnectAsync(string device) => Call(device, BlueZNames.Device, "Connect");

    /// <inheritdoc/>
    public Task DisconnectAsync(string device) => Call(device, BlueZNames.Device, "Disconnect");

    /// <inheritdoc/>
    public Task StartNotifyAsync(string characteristic) => Call(characteristic, BlueZNames.GattCharacteristic, "StartNotify");

    /// <inheritdoc/>
    public Task WriteValueAsync(string characteristic, byte[] value, string type)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(BlueZNames.Service, characteristic, BlueZNames.GattCharacteristic, "WriteValue", "aya{sv}");
        writer.WriteArray(value);
        writer.WriteDictionary([new KeyValuePair<string, VariantValue>("type", VariantValue.String(type))]);
        return connection.CallMethodAsync(writer.CreateMessage());
    }

    /// <inheritdoc/>
    public void Dispose() => connection.Dispose();

    /// <summary>Calls a method without arguments or results.</summary>
    private Task Call(string path, string @interface, string member)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(BlueZNames.Service, path, @interface, member);
        return connection.CallMethodAsync(writer.CreateMessage());
    }

    /// <summary>A rule for a signal that BlueZ sends.</summary>
    private static MatchRule BlueZSignal(string @interface, string member) => new()
    {
        Type = MessageType.Signal,
        Sender = BlueZNames.Service,
        Interface = @interface,
        Member = member,
    };

    /// <summary>Subscribes to a signal, and passes each signal that can be read to the handler.</summary>
    private async Task<IDisposable> WatchAsync<T>(MatchRule rule, Func<Message, T> read, Action<T> handler)
        where T : class
    {
        var member = rule.Member ?? string.Empty;
        return await connection.AddMatchAsync(
            rule,
            (message, _) => TryRead(message, read, member),
            (Notification<T?> notification) => Deliver(notification, handler),
            emitOnCapturedContext: false).ConfigureAwait(false);
    }

    /// <summary>Reads a signal, or logs and skips one that does not have the expected content.</summary>
    /// <remarks>
    /// A reader that throws makes Tmds.DBus.Protocol close the connection, or end the subscription,
    /// so one malformed signal would end a scan or a link. It is skipped instead.
    /// </remarks>
    private T? TryRead<T>(Message message, Func<Message, T> read, string member)
        where T : class
    {
        try
        {
            return read(message);
        }
        catch (Exception error)
        {
            log.LogWarning(error, "a {Member} signal that cannot be read was ignored", member);
            return null;
        }
    }

    /// <summary>Passes a signal to its handler, and logs a completion or a handler that fails.</summary>
    /// <remarks>A handler must not throw: Tmds.DBus.Protocol closes the connection when one does.</remarks>
    private void Deliver<T>(Notification<T?> notification, Action<T> handler)
        where T : class
    {
        if (!notification.HasValue)
        {
            log.LogDebug("a BlueZ signal subscription ended: {Type}", notification.Type);
            return;
        }
        if (notification.Value is not { } value)
        {
            return;
        }
        try
        {
            handler(value);
        }
        catch (Exception error)
        {
            log.LogError(error, "handling a BlueZ signal failed");
        }
    }

    /// <summary>Reads the reply of <c>GetManagedObjects</c>, of type <c>a{oa{sa{sv}}}</c>.</summary>
    private static IReadOnlyList<BlueZObject> ReadObjects(Message message)
    {
        var reader = message.GetBodyReader();
        var objects = new List<BlueZObject>();
        var end = reader.ReadDictionaryStart();
        while (reader.HasNext(end))
        {
            objects.Add(ReadObject(ref reader));
        }
        return objects;
    }

    /// <summary>Reads an <c>InterfacesAdded</c> signal, of type <c>oa{sa{sv}}</c>.</summary>
    private static BlueZObject ReadAddedObject(Message message)
    {
        var reader = message.GetBodyReader();
        return ReadObject(ref reader);
    }

    /// <summary>Reads one object path and its interfaces, of type <c>oa{sa{sv}}</c>.</summary>
    private static BlueZObject ReadObject(ref Reader reader)
    {
        var path = reader.ReadObjectPathAsString();
        var interfaces = new Dictionary<string, IReadOnlyDictionary<string, VariantValue>>();
        var end = reader.ReadDictionaryStart();
        while (reader.HasNext(end))
        {
            var name = reader.ReadString();
            interfaces[name] = reader.ReadDictionaryOfStringToVariantValue();
        }
        return new BlueZObject(path, interfaces);
    }

    /// <summary>Reads an <c>InterfacesRemoved</c> signal, of type <c>oas</c>.</summary>
    private static BlueZRemoval ReadRemoval(Message message)
    {
        var reader = message.GetBodyReader();
        var path = reader.ReadObjectPathAsString();
        return new BlueZRemoval(path, reader.ReadArrayOfString());
    }

    /// <summary>Reads the former owner from a <c>NameOwnerChanged</c> signal, of type <c>sss</c>.</summary>
    private static string ReadFormerOwner(Message message)
    {
        var reader = message.GetBodyReader();
        reader.ReadString();
        return reader.ReadString();
    }

    /// <summary>Reads a <c>PropertiesChanged</c> signal, of type <c>sa{sv}as</c>.</summary>
    private static BlueZPropertiesChange ReadChange(Message message)
    {
        var reader = message.GetBodyReader();
        var @interface = reader.ReadString();
        var changed = reader.ReadDictionaryOfStringToVariantValue();
        return new BlueZPropertiesChange(message.PathAsString ?? string.Empty, @interface, changed);
    }
}
#endif
