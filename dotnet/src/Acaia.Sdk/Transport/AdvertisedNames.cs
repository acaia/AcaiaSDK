namespace Acaia.Sdk.Transport;

/// <summary>
/// The names that supported scales advertised during one scan, by Bluetooth address.
/// </summary>
/// <remarks>
/// A scale often puts its name in the scan response only, so most advertisements from it carry no
/// name. This table lets those advertisements be reported under the name seen earlier. It holds
/// only names of supported scales, and each scan uses its own table, which ends with the scan.
/// </remarks>
internal sealed class AdvertisedNames
{
    /// <summary>
    /// The most addresses the table holds. Nearby phones that randomize their address, or a device
    /// that spoofs scale names, could otherwise make it grow without limit during a long scan. When
    /// the limit is reached the table starts again empty: a scale is then reported again as soon as
    /// it sends its next scan response.
    /// </summary>
    public const int Capacity = 256;

    private readonly Func<string, bool> isSupportedName;
    private readonly Dictionary<ulong, string> names = [];
    private readonly Lock gate = new();

    /// <summary>Creates an empty table.</summary>
    /// <param name="isSupportedName">Whether an advertised name belongs to a supported scale.</param>
    public AdvertisedNames(Func<string, bool> isSupportedName) => this.isSupportedName = isSupportedName;

    /// <summary>The number of addresses held.</summary>
    public int Count
    {
        get
        {
            lock (gate)
            {
                return names.Count;
            }
        }
    }

    /// <summary>Records the name of one advertisement and returns the name to report for its address.</summary>
    /// <param name="address">The Bluetooth address of the advertisement.</param>
    /// <param name="advertised">The name in the advertisement, or <see langword="null"/> or empty when it has none.</param>
    /// <returns>The name of the supported scale at this address, or <see langword="null"/> when it is not one.</returns>
    public string? Resolve(ulong address, string? advertised)
    {
        lock (gate)
        {
            if (string.IsNullOrEmpty(advertised))
            {
                return names.GetValueOrDefault(address);
            }
            if (!isSupportedName(advertised))
            {
                // The address now names another device.
                names.Remove(address);
                return null;
            }
            if (names.Count >= Capacity && !names.ContainsKey(address))
            {
                names.Clear();
            }
            names[address] = advertised;
            return advertised;
        }
    }
}
