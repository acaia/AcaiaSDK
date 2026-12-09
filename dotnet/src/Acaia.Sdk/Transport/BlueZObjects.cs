#if !WINDOWS
using Tmds.DBus.Protocol;

namespace Acaia.Sdk.Transport;

/// <summary>The characteristics of the service of the protocol that a connected scale offers.</summary>
/// <param name="Match">The service of the table that the scale offers.</param>
/// <param name="Notify">The path of the characteristic the scale notifies on.</param>
/// <param name="Write">The path of the characteristic to write to. The same path as <paramref name="Notify"/> when the service shares one.</param>
/// <param name="WriteType">The write type: <c>command</c> for a write without response, or else <c>request</c>.</param>
internal sealed record BlueZGattPaths(ScaleService Match, string Notify, string Write, string WriteType);

/// <summary>Finds the adapter, a device, and the characteristics of the protocol among the objects of BlueZ.</summary>
internal static class BlueZObjects
{
    /// <summary>The write type of a write without response.</summary>
    public const string WriteCommand = "command";

    /// <summary>The write type of a write with response.</summary>
    public const string WriteRequest = "request";

    /// <summary>Finds the adapter to use: the first one by path, usually <c>/org/bluez/hci0</c>.</summary>
    /// <returns>The path of the adapter.</returns>
    /// <exception cref="AcaiaException">
    /// With <see cref="BluetoothIssue.Unsupported"/> when there is no adapter, or
    /// <see cref="BluetoothIssue.PoweredOff"/> when it is switched off.
    /// </exception>
    public static string PoweredAdapter(IReadOnlyList<BlueZObject> objects)
    {
        var adapter = objects
            .Where(item => item.Interface(BlueZNames.Adapter) is not null)
            .OrderBy(item => item.Path, StringComparer.Ordinal)
            .FirstOrDefault()
            ?? throw new AcaiaException(BluetoothIssue.Unsupported);
        if (BlueZProperties.Bool(adapter.Interface(BlueZNames.Adapter)!, "Powered") != true)
        {
            throw new AcaiaException(BluetoothIssue.PoweredOff);
        }
        return adapter.Path;
    }

    /// <summary>Finds the path of the device with an address, below an adapter.</summary>
    /// <returns>The path of the device.</returns>
    /// <exception cref="AcaiaException">With <see cref="AcaiaErrorKind.ScaleNotFound"/> when BlueZ does not know the device.</exception>
    public static string Device(IReadOnlyList<BlueZObject> objects, string adapter, ulong address) =>
        objects.FirstOrDefault(item =>
                item.Interface(BlueZNames.Device) is { } device
                && BlueZProperties.IsAtOrBelow(item.Path, adapter)
                && BlueZProperties.Address(item.Path, device) == address)?.Path
            ?? throw new AcaiaException(AcaiaErrorKind.ScaleNotFound);

    /// <summary>Finds the service of the protocol on a device, and its characteristics.</summary>
    /// <param name="objects">The objects of BlueZ, after the services of the device were resolved.</param>
    /// <param name="device">The path of the device.</param>
    /// <returns>The paths of the characteristics.</returns>
    /// <exception cref="AcaiaException">
    /// With <see cref="AcaiaErrorKind.ServiceNotFound"/> when the device offers no service of the
    /// protocol, lacks one of its characteristics, or its characteristic does not notify.
    /// </exception>
    public static BlueZGattPaths Gatt(IReadOnlyList<BlueZObject> objects, string device)
    {
        var services = objects
            .Where(item => item.Interface(BlueZNames.GattService) is not null && BlueZProperties.IsAtOrBelow(item.Path, device))
            .Select(item => (item.Path, Uuid: Uuid(item.Interface(BlueZNames.GattService)!)))
            .Where(service => service.Uuid is not null)
            .ToList();
        var match = BluetoothProfile.Service(services.Select(service => service.Uuid!.Value))
            ?? throw new AcaiaException(AcaiaErrorKind.ServiceNotFound);
        var servicePath = services.First(service => service.Uuid == match.Service).Path;
        var notify = Characteristic(objects, servicePath, match.Notify);
        var write = match.SharesCharacteristic ? notify : Characteristic(objects, servicePath, match.Write);
        var notifyFlags = Flags(notify);
        if (!notifyFlags.Contains("notify") && !notifyFlags.Contains("indicate"))
        {
            throw new AcaiaException(AcaiaErrorKind.ServiceNotFound);
        }
        var writeType = Flags(write).Contains("write-without-response") ? WriteCommand : WriteRequest;
        return new BlueZGattPaths(match, notify.Path, write.Path, writeType);
    }

    /// <summary>Finds a characteristic of a service by UUID.</summary>
    private static BlueZObject Characteristic(IReadOnlyList<BlueZObject> objects, string servicePath, Guid uuid) =>
        objects.FirstOrDefault(item =>
                BlueZProperties.IsAtOrBelow(item.Path, servicePath)
                && item.Interface(BlueZNames.GattCharacteristic) is { } characteristic
                && Uuid(characteristic) == uuid)
            ?? throw new AcaiaException(AcaiaErrorKind.ServiceNotFound);

    /// <summary>The <c>Flags</c> property of a characteristic, such as <c>notify</c> and <c>write-without-response</c>.</summary>
    private static IReadOnlyList<string> Flags(BlueZObject characteristic) =>
        BlueZProperties.Strings(characteristic.Interface(BlueZNames.GattCharacteristic)!, "Flags") ?? [];

    /// <summary>The <c>UUID</c> property of a service or characteristic.</summary>
    private static Guid? Uuid(IReadOnlyDictionary<string, VariantValue> properties) =>
        BlueZProperties.String(properties, "UUID") is { } text && Guid.TryParse(text, out var uuid) ? uuid : null;
}
#endif
