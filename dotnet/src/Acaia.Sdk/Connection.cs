using Acaia.Sdk.Protocol;

namespace Acaia.Sdk;

/// <summary>A scale found by <see cref="AcaiaCentral.ScanAsync"/>.</summary>
public sealed record DiscoveredScale
{
    /// <summary>Creates a discovered scale from a scan result.</summary>
    internal DiscoveredScale(ulong id, string name, int? rssi, ScaleModel model)
    {
        Id = id;
        Name = name;
        Rssi = rssi;
        Model = model;
    }

    /// <summary>The Bluetooth address of the scale, as a 48-bit number.</summary>
    public ulong Id { get; }

    /// <summary>The Bluetooth name the scale advertises.</summary>
    public string Name { get; }

    /// <summary>The signal strength in dBm when the scale was found, or <see langword="null"/> when it is not known.</summary>
    public int? Rssi { get; }

    /// <summary>
    /// Whether the scale has a timer. Umbra and Umbra Duo have none. A scale whose name begins with
    /// <c>ACAIAS</c> but not with <c>ACAIAS-P</c> is treated as Umbra.
    /// </summary>
    public bool HasTimer => Model.HasTimer();

    /// <summary>The model identified from the name.</summary>
    internal ScaleModel Model { get; }

    /// <summary>
    /// Whether the scale gets the heartbeat command: the original Pearl, or a Lunar with the same name
    /// prefix. See section 5.1 of the Acaia Open Protocol.
    /// </summary>
    internal bool NeedsHeartbeat => ScaleModels.NeedsHeartbeat(Name);

    /// <summary>
    /// Creates a value for previews and tests. <see cref="AcaiaCentral.ConnectAsync"/> connects only
    /// to a scale that can be reached, so a value created here can be connected to only when a scan
    /// has found the same scale.
    /// </summary>
    /// <param name="id">The Bluetooth address of the scale.</param>
    /// <param name="name">The Bluetooth name. It must be the name of a supported model.</param>
    /// <param name="rssi">The signal strength in dBm, or <see langword="null"/>.</param>
    /// <returns>The scale, or <see langword="null"/> when the name is not the name of a supported model.</returns>
    public static DiscoveredScale? Create(ulong id, string name, int? rssi = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        return ScaleModels.FromAdvertisedName(name) is { } model ? new DiscoveredScale(id, name, rssi, model) : null;
    }
}

/// <summary>The direction of a raw packet.</summary>
public enum PacketDirection
{
    /// <summary>Written by the SDK to the scale.</summary>
    Sent,

    /// <summary>Notified by the scale.</summary>
    Received,
}

/// <summary>The bytes of one Bluetooth write or one Bluetooth notification, for diagnostics.</summary>
/// <remarks>
/// A packet is not always one frame: a frame from the scale can be split over several notifications,
/// and one notification can hold more than one frame. Packets from the scale can also hold messages
/// that this SDK does not decode. The Acaia Open Protocol describes the ones it does.
/// </remarks>
public sealed class RawPacket
{
    private readonly byte[] bytes;

    /// <summary>Creates a packet.</summary>
    /// <param name="direction">The direction.</param>
    /// <param name="bytes">The bytes. They are copied.</param>
    /// <param name="timestamp">When the packet was written or received.</param>
    public RawPacket(PacketDirection direction, ReadOnlySpan<byte> bytes, DateTimeOffset timestamp)
    {
        Direction = direction;
        this.bytes = bytes.ToArray();
        Timestamp = timestamp;
    }

    /// <summary>The direction of the packet.</summary>
    public PacketDirection Direction { get; }

    /// <summary>The bytes of the packet.</summary>
    public ReadOnlyMemory<byte> Bytes => bytes;

    /// <summary>When the SDK wrote or received the packet.</summary>
    public DateTimeOffset Timestamp { get; }

    /// <summary>The bytes in uppercase hexadecimal, separated by spaces, for example <c>EF DD 00 02 00 02 00</c>.</summary>
    public string HexString => string.Join(' ', bytes.Select(value => value.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));

    /// <inheritdoc/>
    public override string ToString() => $"{Direction} {HexString}";
}

/// <summary>Why a connection to a scale ended.</summary>
public enum DisconnectReason
{
    /// <summary>The application disconnected, or cancelled the connection attempt.</summary>
    Requested,

    /// <summary>The link dropped, or the scale stopped sending data.</summary>
    ConnectionLost,
}

/// <summary>The state of the connection to a scale.</summary>
public sealed record ConnectionState
{
    private ConnectionState(DisconnectReason? reason)
    {
        Reason = reason;
    }

    /// <summary>The scale is connected and sending data.</summary>
    public static ConnectionState Connected { get; } = new((DisconnectReason?)null);

    /// <summary>
    /// The connection ended. An <see cref="AcaiaScale"/> does not reconnect; connect again to get a new one.
    /// </summary>
    /// <param name="reason">Why the connection ended.</param>
    /// <returns>The state.</returns>
    public static ConnectionState Disconnected(DisconnectReason reason) => new(reason);

    /// <summary>Whether the scale is connected.</summary>
    public bool IsConnected => Reason is null;

    /// <summary>Why the connection ended, or <see langword="null"/> while the scale is connected.</summary>
    public DisconnectReason? Reason { get; }

    /// <inheritdoc/>
    public override string ToString() => Reason is { } reason ? $"Disconnected({reason})" : "Connected";
}
