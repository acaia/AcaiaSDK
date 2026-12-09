namespace Acaia.Sdk.Protocol;

/// <summary>
/// The checksum of a frame payload, as defined in section 3 of the Acaia Open Protocol.
/// </summary>
/// <remarks>The checksum covers the payload only, not the frame header or the message type.</remarks>
/// <param name="First">The sum of the payload bytes at even indices, modulo 256.</param>
/// <param name="Second">The sum of the payload bytes at odd indices, modulo 256.</param>
internal readonly record struct Checksum(byte First, byte Second)
{
    /// <summary>The number of checksum bytes at the end of a frame.</summary>
    public const int ByteCount = 2;

    /// <summary>Computes the checksum of a payload. An empty payload has the checksum <c>00 00</c>.</summary>
    /// <param name="payload">The payload bytes of a frame.</param>
    /// <returns>The checksum.</returns>
    public static Checksum Of(ReadOnlySpan<byte> payload)
    {
        byte even = 0;
        byte odd = 0;
        for (var index = 0; index < payload.Length; index++)
        {
            if (index % 2 == 0)
            {
                even = unchecked((byte)(even + payload[index]));
            }
            else
            {
                odd = unchecked((byte)(odd + payload[index]));
            }
        }
        return new Checksum(even, odd);
    }

    /// <summary>The two checksum bytes in the order they appear in a frame.</summary>
    public byte[] Bytes => [First, Second];
}
