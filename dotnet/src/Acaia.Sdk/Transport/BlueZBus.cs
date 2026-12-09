#if !WINDOWS
using Tmds.DBus.Protocol;

namespace Acaia.Sdk.Transport;

/// <summary>The D-Bus names of BlueZ, the Bluetooth service of Linux, that the SDK uses.</summary>
internal static class BlueZNames
{
    /// <summary>The bus name of BlueZ.</summary>
    public const string Service = "org.bluez";

    /// <summary>The path below which BlueZ exports its adapters and devices.</summary>
    public const string Root = "/org/bluez";

    /// <summary>The interface of a Bluetooth adapter.</summary>
    public const string Adapter = "org.bluez.Adapter1";

    /// <summary>The interface of a remote device.</summary>
    public const string Device = "org.bluez.Device1";

    /// <summary>The interface of a GATT service of a remote device.</summary>
    public const string GattService = "org.bluez.GattService1";

    /// <summary>The interface of a GATT characteristic of a remote device.</summary>
    public const string GattCharacteristic = "org.bluez.GattCharacteristic1";

    /// <summary>The standard interface that lists the objects of a service.</summary>
    public const string ObjectManager = "org.freedesktop.DBus.ObjectManager";

    /// <summary>The standard interface that reads properties and reports their changes.</summary>
    public const string Properties = "org.freedesktop.DBus.Properties";
}

/// <summary>One object that BlueZ exports, with the properties of each of its interfaces.</summary>
/// <param name="Path">The object path.</param>
/// <param name="Interfaces">The properties, by interface name and then by property name.</param>
internal sealed record BlueZObject(string Path, IReadOnlyDictionary<string, IReadOnlyDictionary<string, VariantValue>> Interfaces)
{
    /// <summary>The properties of one interface, or <see langword="null"/> when the object does not implement it.</summary>
    public IReadOnlyDictionary<string, VariantValue>? Interface(string name) => Interfaces.GetValueOrDefault(name);
}

/// <summary>Properties of one interface of one object that changed.</summary>
/// <param name="Path">The object path.</param>
/// <param name="Interface">The interface whose properties changed.</param>
/// <param name="Changed">The new values, by property name.</param>
internal sealed record BlueZPropertiesChange(string Path, string Interface, IReadOnlyDictionary<string, VariantValue> Changed);

/// <summary>Interfaces that BlueZ removed from one object, for example when an adapter is unplugged.</summary>
/// <param name="Path">The object path.</param>
/// <param name="Interfaces">The names of the interfaces removed.</param>
internal sealed record BlueZRemoval(string Path, IReadOnlyList<string> Interfaces);

/// <summary>
/// One connection to the system bus, with the few BlueZ calls and signals the SDK needs. Disposing
/// it closes the connection, which also ends the signal subscriptions and any discovery that this
/// connection started.
/// </summary>
internal interface IBlueZBus : IDisposable
{
    /// <summary>Completes when the connection to the bus ends, with the reason, or <see langword="null"/> after disposal.</summary>
    Task<Exception?> Closed { get; }

    /// <summary>Lists every object BlueZ exports: adapters, devices, services, and characteristics.</summary>
    Task<IReadOnlyList<BlueZObject>> GetManagedObjectsAsync();

    /// <summary>Calls the handler for each object BlueZ adds, such as a newly discovered device.</summary>
    /// <returns>A subscription that ends when disposed.</returns>
    Task<IDisposable> WatchInterfacesAddedAsync(Action<BlueZObject> handler);

    /// <summary>Calls the handler for each object whose interfaces BlueZ removes, such as an adapter that is unplugged.</summary>
    /// <returns>A subscription that ends when disposed.</returns>
    Task<IDisposable> WatchInterfacesRemovedAsync(Action<BlueZRemoval> handler);

    /// <summary>
    /// Calls the handler when BlueZ leaves the bus, for example when its service stops. The objects
    /// and the discovery of the BlueZ that left are gone with it.
    /// </summary>
    /// <returns>A subscription that ends when disposed.</returns>
    Task<IDisposable> WatchServiceLostAsync(Action handler);

    /// <summary>Calls the handler for each change of properties of an object at or below a path.</summary>
    /// <returns>A subscription that ends when disposed.</returns>
    Task<IDisposable> WatchPropertiesChangedAsync(string pathNamespace, Action<BlueZPropertiesChange> handler);

    /// <summary>Calls <c>Adapter1.SetDiscoveryFilter</c>.</summary>
    Task SetDiscoveryFilterAsync(string adapter, IReadOnlyDictionary<string, VariantValue> filter);

    /// <summary>Calls <c>Adapter1.StartDiscovery</c>.</summary>
    Task StartDiscoveryAsync(string adapter);

    /// <summary>Calls <c>Adapter1.StopDiscovery</c>.</summary>
    Task StopDiscoveryAsync(string adapter);

    /// <summary>Calls <c>Device1.Connect</c>.</summary>
    Task ConnectAsync(string device);

    /// <summary>Calls <c>Device1.Disconnect</c>.</summary>
    Task DisconnectAsync(string device);

    /// <summary>Calls <c>GattCharacteristic1.StartNotify</c>.</summary>
    Task StartNotifyAsync(string characteristic);

    /// <summary>Calls <c>GattCharacteristic1.WriteValue</c> with the write type option.</summary>
    /// <param name="characteristic">The path of the characteristic.</param>
    /// <param name="value">The bytes to write.</param>
    /// <param name="type"><c>command</c> for a write without response, or <c>request</c> for a write with response.</param>
    Task WriteValueAsync(string characteristic, byte[] value, string type);
}
#endif
