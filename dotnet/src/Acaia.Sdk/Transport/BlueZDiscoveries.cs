#if !WINDOWS
using Tmds.DBus.Protocol;

namespace Acaia.Sdk.Transport;

/// <summary>
/// Turns the devices and property changes BlueZ reports during one scan into discoveries of
/// supported scales.
/// </summary>
/// <remarks>
/// A device is reported when it first appears with the name of a supported scale, and again each
/// time its name or its signal strength changes. Changes of other properties, which BlueZ also
/// reports for every advertisement, are not reported. BlueZ sends the name of a known device only
/// once, so the names are remembered, by address, in an <see cref="AdvertisedNames"/> table.
/// </remarks>
internal sealed class BlueZDiscoveries
{
    private readonly string adapter;
    private readonly AdvertisedNames names;

    /// <summary>Creates the table of one scan.</summary>
    /// <param name="adapter">The path of the adapter that scans. Devices of other adapters are ignored.</param>
    /// <param name="isSupportedName">Whether an advertised name belongs to a supported scale.</param>
    public BlueZDiscoveries(string adapter, Func<string, bool> isSupportedName)
    {
        this.adapter = adapter;
        names = new AdvertisedNames(isSupportedName);
    }

    /// <summary>A device that BlueZ already knew at the start of the scan, or that it just added.</summary>
    /// <param name="item">The object, which may not be a device.</param>
    /// <returns>The discovery to report, or <see langword="null"/>.</returns>
    public TransportDiscovery? Added(BlueZObject item) =>
        item.Interface(BlueZNames.Device) is { } device ? Report(item.Path, device, BlueZProperties.AdvertisedName(device)) : null;

    /// <summary>A change of properties.</summary>
    /// <param name="change">The change, which may concern an object other than a device.</param>
    /// <returns>The discovery to report, or <see langword="null"/>.</returns>
    public TransportDiscovery? Changed(BlueZPropertiesChange change)
    {
        if (change.Interface != BlueZNames.Device)
        {
            return null;
        }
        var changed = change.Changed;
        var name = BlueZProperties.AdvertisedName(changed);
        if (name is null && !changed.ContainsKey("RSSI"))
        {
            return null;
        }
        return Report(change.Path, changed, name);
    }

    /// <summary>Records the name of a device, and returns its discovery when it is a supported scale.</summary>
    private TransportDiscovery? Report(string path, IReadOnlyDictionary<string, VariantValue> properties, string? name)
    {
        if (!path.StartsWith(adapter + "/", StringComparison.Ordinal) || BlueZProperties.Address(path, properties) is not { } address)
        {
            return null;
        }
        return names.Resolve(address, name) is { } resolved
            ? new TransportDiscovery(address, resolved, BlueZProperties.Int16(properties, "RSSI"))
            : null;
    }
}
#endif
