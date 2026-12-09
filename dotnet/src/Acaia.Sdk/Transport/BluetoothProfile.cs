using System.Globalization;

namespace Acaia.Sdk.Transport;

/// <summary>
/// One Bluetooth service a scale can offer, with the characteristics to use. See section 2.2 of
/// the Acaia Open Protocol.
/// </summary>
/// <param name="Service">The UUID of the service.</param>
/// <param name="Notify">The characteristic the scale notifies on.</param>
/// <param name="Write">
/// The characteristic the application writes to. One service uses the same characteristic for both
/// directions.
/// </param>
internal sealed record ScaleService(Guid Service, Guid Notify, Guid Write)
{
    /// <summary>Whether one characteristic carries both directions.</summary>
    public bool SharesCharacteristic => Notify == Write;

    /// <summary>Creates a service from UUID strings, each one of 16 or 128 bits.</summary>
    public static ScaleService Of(string service, string notify, string write) =>
        new(BluetoothProfile.Uuid(service), BluetoothProfile.Uuid(notify), BluetoothProfile.Uuid(write));
}

/// <summary>The Bluetooth identifiers and limits of the protocol. See section 2 of the Acaia Open Protocol.</summary>
internal static class BluetoothProfile
{
    /// <summary>The prefix of a 128-bit UUID made from a 16-bit one, before the 16 bits.</summary>
    private const string BasePrefix = "0000";

    /// <summary>The rest of the Bluetooth base UUID, after the 16 bits.</summary>
    private const string BaseSuffix = "-0000-1000-8000-00805F9B34FB";

    /// <summary>The number of hexadecimal digits of a 16-bit UUID.</summary>
    private const int ShortUuidLength = 4;

    /// <summary>The longest time to wait for a link to open, over all attempts.</summary>
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The attempts to open a link. Two attempts that each fail to connect within 4.5 seconds, with
    /// half a second between them, fit in <see cref="ConnectTimeout"/>. Once an attempt has
    /// connected, only <see cref="ConnectTimeout"/> limits it: discovering the services takes
    /// several seconds on some models.
    /// </summary>
    public static ConnectionAttemptPolicy ConnectAttempts { get; } =
        new(
            Attempts: 2,
            AttemptTimeout: TimeSpan.FromSeconds(4.5),
            RetryDelay: TimeSpan.FromSeconds(0.5),
            Timeout: ConnectTimeout);

    /// <summary>The services of the protocol, in the order of the table. A scale offers one of them.</summary>
    public static IReadOnlyList<ScaleService> Services { get; } =
    [
        ScaleService.Of(service: "1820", notify: "2A80", write: "2A80"),
        ScaleService.Of(
            service: "49535343-FE7D-4AE5-8FA9-9FAFD205E455",
            notify: "49535343-1E4D-4BD9-BA61-23C647249616",
            write: "49535343-8841-43F4-A8D4-ECBE34729BB3"),
        ScaleService.Of(
            service: "0000FE40-CC7A-482A-984A-7F2ED5B3E58F",
            notify: "0000FE42-8E22-4541-9D4C-21EDAE82ED19",
            write: "0000FE41-8E22-4541-9D4C-21EDAE82ED19"),
    ];

    /// <summary>Finds the service to use among the services a device offers.</summary>
    /// <param name="offered">The UUIDs of the services the device offers.</param>
    /// <returns>The first service of the table that the device offers, or <see langword="null"/>.</returns>
    public static ScaleService? Service(IEnumerable<Guid> offered)
    {
        var offeredSet = offered.ToHashSet();
        return Services.FirstOrDefault(service => offeredSet.Contains(service.Service));
    }

    /// <summary>Parses a UUID. A 16-bit UUID, such as <c>2A80</c>, becomes the 128-bit UUID of the Bluetooth base.</summary>
    /// <param name="value">Four hexadecimal digits, or a 128-bit UUID in its usual form.</param>
    /// <returns>The UUID.</returns>
    public static Guid Uuid(string value) => Guid.Parse(
        value.Length == ShortUuidLength ? BasePrefix + value + BaseSuffix : value,
        CultureInfo.InvariantCulture);
}
