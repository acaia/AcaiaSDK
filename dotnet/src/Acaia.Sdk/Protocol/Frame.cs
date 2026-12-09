namespace Acaia.Sdk.Protocol;

/// <summary>The message types of the Acaia Open Protocol.</summary>
internal static class MessageType
{
    /// <summary>Heartbeat command, application to scale.</summary>
    public const byte Heartbeat = 0x00;

    /// <summary>Tare command, application to scale.</summary>
    public const byte Tare = 0x04;

    /// <summary>Status request command, application to scale.</summary>
    public const byte StatusRequest = 0x06;

    /// <summary>Status message, scale to application.</summary>
    public const byte Status = 0x08;

    /// <summary>Identify command, application to scale.</summary>
    public const byte Identify = 0x0B;

    /// <summary>Notification request (application to scale) and event message (scale to application).</summary>
    public const byte Event = 0x0C;

    /// <summary>Timer command (application to scale) and timer message (scale to application).</summary>
    public const byte Timer = 0x0D;

    /// <summary>The length of the payload of a timer message, which has a fixed length.</summary>
    public const int TimerPayloadLength = 2;

    /// <summary>Whether an application receives this type with a payload that begins with a length byte.</summary>
    /// <param name="type">The message type byte.</param>
    /// <returns><see langword="true"/> for the status and event messages.</returns>
    public static bool HasLengthByte(byte type) => type is Status or Event;

    /// <summary>The length of the payload of a received type whose payload has a fixed length.</summary>
    /// <param name="type">The message type byte.</param>
    /// <returns>The length in bytes, or <see langword="null"/> when the type has no fixed length.</returns>
    public static int? FixedPayloadLength(byte type) => type == Timer ? TimerPayloadLength : null;
}

/// <summary>
/// One protocol frame: header, message type, payload, and checksum. See section 3 of the Acaia Open Protocol.
/// </summary>
internal sealed class Frame : IEquatable<Frame>
{
    /// <summary>The first byte of the frame header.</summary>
    public const byte HeaderFirst = 0xEF;

    /// <summary>The second byte of the frame header.</summary>
    public const byte HeaderSecond = 0xDD;

    /// <summary>The number of header bytes.</summary>
    public const int HeaderLength = 2;

    /// <summary>The number of bytes before the payload: the header and the message type.</summary>
    public const int PrefixLength = HeaderLength + 1;

    /// <summary>The number of bytes in a frame besides the payload: header, message type, and checksum.</summary>
    public const int Overhead = PrefixLength + Checksum.ByteCount;

    private readonly byte[] payload;

    /// <summary>Creates a frame.</summary>
    /// <param name="type">The message type byte.</param>
    /// <param name="payload">The payload bytes. They are copied.</param>
    public Frame(byte type, ReadOnlySpan<byte> payload)
    {
        Type = type;
        this.payload = payload.ToArray();
    }

    /// <summary>The message type byte.</summary>
    public byte Type { get; }

    /// <summary>The payload bytes, without header, message type, or checksum.</summary>
    public ReadOnlySpan<byte> Payload => payload;

    /// <summary>The complete frame as it is written to, or read from, the scale.</summary>
    public byte[] Bytes
    {
        get
        {
            var checksum = Checksum.Of(payload);
            return [HeaderFirst, HeaderSecond, Type, .. payload, checksum.First, checksum.Second];
        }
    }

    /// <inheritdoc/>
    public bool Equals(Frame? other) =>
        other is not null && other.Type == Type && other.payload.AsSpan().SequenceEqual(payload);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as Frame);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Type, payload.Length);

    /// <inheritdoc/>
    public override string ToString() => $"Frame({Type:X2}: {Convert.ToHexString(payload)})";
}
