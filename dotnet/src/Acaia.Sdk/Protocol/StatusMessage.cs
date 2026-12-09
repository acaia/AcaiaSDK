namespace Acaia.Sdk.Protocol;

/// <summary>
/// Decodes status messages (message type <c>08</c>). See section 6.5 of the Acaia Open Protocol.
/// </summary>
/// <remarks>
/// The battery level is read on every model. The unit is read at the position section 7 gives for
/// the model. Every other byte of the message is reserved.
/// </remarks>
internal static class StatusMessage
{
    /// <summary>The index of the byte that holds the battery level.</summary>
    private const int BatteryIndex = 1;

    /// <summary>The bits of that byte that hold the battery level. Bit 7 is reserved.</summary>
    private const byte BatteryMask = 0x7F;

    /// <summary>The bits of the unit byte that hold the unit. Bit 7 is reserved.</summary>
    private const byte UnitMask = 0x7F;

    /// <summary>
    /// Encodes the shortest status payload that carries a battery level. The SDK never sends this
    /// payload to a scale. The simulated scale uses it to produce the messages a real scale sends.
    /// </summary>
    /// <param name="batteryPercent">The battery level. Only bits 0 to 6 are kept.</param>
    /// <returns>The length byte followed by the battery byte.</returns>
    public static byte[] Payload(byte batteryPercent) => [BatteryIndex + 1, (byte)(batteryPercent & BatteryMask)];

    /// <summary>Reads the battery level from a status message.</summary>
    /// <param name="payload">The payload of the message, beginning with its length byte.</param>
    /// <returns>The battery level as a percentage, or <see langword="null"/> if the payload is too short to contain it.</returns>
    public static byte? BatteryPercent(ReadOnlySpan<byte> payload) =>
        payload.Length > BatteryIndex ? (byte)(payload[BatteryIndex] & BatteryMask) : null;

    /// <summary>Reads the unit from a status message.</summary>
    /// <param name="payload">The payload of the message, beginning with its length byte.</param>
    /// <param name="index">The index of the unit byte for the model in use.</param>
    /// <returns>The unit, or <see langword="null"/> if the payload is too short to contain it.</returns>
    public static WeightUnit? Unit(ReadOnlySpan<byte> payload, int index)
    {
        if (index < 0 || index >= payload.Length)
        {
            return null;
        }
        // The values 1 and 5 mean ounces. Every other value means grams.
        return (payload[index] & UnitMask) is 1 or 5 ? WeightUnit.Ounces : WeightUnit.Grams;
    }

    /// <summary>Reads everything this SDK uses from a status message.</summary>
    /// <param name="payload">The payload of the message, beginning with its length byte.</param>
    /// <param name="unitIndex">
    /// The index of the unit byte for the model in use, or <see langword="null"/> when the model does
    /// not report the unit.
    /// </param>
    /// <returns>The reading, or <see langword="null"/> if the payload is too short to contain the battery level.</returns>
    public static StatusReading? Reading(ReadOnlySpan<byte> payload, int? unitIndex)
    {
        if (BatteryPercent(payload) is not { } battery)
        {
            return null;
        }
        return new StatusReading(battery, unitIndex is { } index ? Unit(payload, index) : null);
    }
}
