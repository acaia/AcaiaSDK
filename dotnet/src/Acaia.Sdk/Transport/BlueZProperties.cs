#if !WINDOWS
using System.Globalization;
using Tmds.DBus.Protocol;

namespace Acaia.Sdk.Transport;

/// <summary>
/// Reads the D-Bus properties of BlueZ objects. A property that is missing or has an unexpected
/// type reads as <see langword="null"/>, so that a change in BlueZ never throws here.
/// </summary>
internal static class BlueZProperties
{
    /// <summary>The number of bytes of a Bluetooth address.</summary>
    private const int AddressLength = 6;

    /// <summary>The prefix of the last element of the path of a device, before its address.</summary>
    private const string DevicePrefix = "dev_";

    /// <summary>Reads a string property.</summary>
    public static string? String(IReadOnlyDictionary<string, VariantValue> properties, string name) =>
        properties.TryGetValue(name, out var value) && value.Type == VariantValueType.String ? value.GetString() : null;

    /// <summary>Reads an object path property.</summary>
    public static string? ObjectPath(IReadOnlyDictionary<string, VariantValue> properties, string name) =>
        properties.TryGetValue(name, out var value) && value.Type == VariantValueType.ObjectPath ? value.GetObjectPathAsString() : null;

    /// <summary>Reads a boolean property.</summary>
    public static bool? Bool(IReadOnlyDictionary<string, VariantValue> properties, string name) =>
        properties.TryGetValue(name, out var value) && value.Type == VariantValueType.Bool ? value.GetBool() : null;

    /// <summary>Reads a 16-bit signed integer property, such as <c>RSSI</c>.</summary>
    public static short? Int16(IReadOnlyDictionary<string, VariantValue> properties, string name) =>
        properties.TryGetValue(name, out var value) && value.Type == VariantValueType.Int16 ? value.GetInt16() : null;

    /// <summary>Reads a property that is an array of strings, such as <c>Flags</c>.</summary>
    public static IReadOnlyList<string>? Strings(IReadOnlyDictionary<string, VariantValue> properties, string name) =>
        properties.TryGetValue(name, out var value) && IsArrayOf(value, VariantValueType.String) ? value.GetArray<string>() : null;

    /// <summary>Reads a property that is an array of bytes, such as <c>Value</c>, as a copy.</summary>
    public static byte[]? Bytes(IReadOnlyDictionary<string, VariantValue> properties, string name) =>
        properties.TryGetValue(name, out var value) && IsArrayOf(value, VariantValueType.Byte) ? [.. value.GetArray<byte>()] : null;

    /// <summary>The name a device advertises: <c>Name</c>, or else <c>Alias</c>.</summary>
    /// <remarks>
    /// BlueZ sets <c>Alias</c> to the name when no alias was chosen, and to a form of the address
    /// when the device has no name. A form of the address is never the name of a supported scale.
    /// </remarks>
    public static string? AdvertisedName(IReadOnlyDictionary<string, VariantValue> device) =>
        String(device, "Name") ?? String(device, "Alias");

    /// <summary>The Bluetooth address of a device, from its <c>Address</c> property or else from its path.</summary>
    public static ulong? Address(string path, IReadOnlyDictionary<string, VariantValue> device) =>
        String(device, "Address") is { } text && ParseAddress(text) is { } address ? address : AddressOfPath(path);

    /// <summary>Parses an address of the form <c>AA:BB:CC:DD:EE:FF</c>.</summary>
    /// <returns>The address, or <see langword="null"/> when the text is not one.</returns>
    public static ulong? ParseAddress(string text) => ParseHexBytes(text, ':');

    /// <summary>The address in the last element of the path of a device, such as <c>dev_AA_BB_CC_DD_EE_FF</c>.</summary>
    /// <returns>The address, or <see langword="null"/> when the path is not that of a device.</returns>
    public static ulong? AddressOfPath(string path)
    {
        var last = path[(path.LastIndexOf('/') + 1)..];
        return last.StartsWith(DevicePrefix, StringComparison.Ordinal) ? ParseHexBytes(last[DevicePrefix.Length..], '_') : null;
    }

    /// <summary>Whether a path is the given parent path or lies below it.</summary>
    public static bool IsAtOrBelow(string path, string parent) =>
        path == parent || path.StartsWith(parent + "/", StringComparison.Ordinal);

    /// <summary>Whether a value is an array whose items have the given type.</summary>
    private static bool IsArrayOf(VariantValue value, VariantValueType itemType) =>
        value.Type == VariantValueType.Array && value.ItemType == itemType;

    /// <summary>Parses six hexadecimal bytes separated by a character, most significant first.</summary>
    private static ulong? ParseHexBytes(string text, char separator)
    {
        var parts = text.Split(separator);
        if (parts.Length != AddressLength)
        {
            return null;
        }
        ulong address = 0;
        foreach (var part in parts)
        {
            if (part.Length != 2 || !byte.TryParse(part, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
            {
                return null;
            }
            address = (address << 8) | value;
        }
        return address;
    }
}
#endif
