namespace Acaia.Sdk.Protocol;

/// <summary>Decodes event messages (message type <c>0C</c>). See section 6.1 of the Acaia Open Protocol.</summary>
internal static class EventMessage
{
    /// <summary>The id of a weight item.</summary>
    private const byte WeightId = 0x05;

    /// <summary>The id of a battery item.</summary>
    private const byte BatteryId = 0x06;

    /// <summary>The id of a timer item.</summary>
    private const byte TimerId = 0x07;

    /// <summary>The id of a key item. It carries nothing this SDK reports, and other items can follow it.</summary>
    private const byte KeyId = 0x08;

    /// <summary>The id of an acknowledgement item. It carries nothing this SDK reports, and other items can follow it.</summary>
    private const byte AcknowledgementId = 0x0B;

    /// <summary>The length of the data of a weight item.</summary>
    private const int WeightLength = 6;

    /// <summary>The number of bytes of the unsigned little-endian weight value.</summary>
    private const int WeightValueLength = 4;

    /// <summary>The index of the decimal-places byte in a weight item.</summary>
    private const int WeightDecimalPlacesIndex = 4;

    /// <summary>The index of the flags byte in a weight item.</summary>
    private const int WeightFlagsIndex = 5;

    /// <summary>The flag bit that is set while the weight is still changing.</summary>
    private const byte ChangingFlag = 0x01;

    /// <summary>The flag bit that is set when the weight is negative.</summary>
    private const byte NegativeFlag = 0x02;

    /// <summary>The index of the state byte, present only in the longer form of the timer item.</summary>
    private const int TimerStateIndex = 3;

    /// <summary>The data length of the battery item.</summary>
    private const int BatteryLength = 1;

    /// <summary>The data length of the key item.</summary>
    private const int KeyLength = 1;

    /// <summary>The data length of the acknowledgement item.</summary>
    private const int AcknowledgementLength = 2;

    /// <summary>
    /// Reads the items of an event message. Key and acknowledgement items are passed over, because
    /// the items after them can hold a weight or a timer value. Reading stops at the first item whose
    /// id is not understood, whose data is incomplete, or whose content is not valid. The items
    /// before it are returned.
    /// </summary>
    /// <param name="payload">The payload of the message, beginning with its length byte.</param>
    /// <param name="timerLength">The length of the timer item for the connected scale model.</param>
    /// <returns>The items in the order they appear.</returns>
    public static IReadOnlyList<EventItem> Items(ReadOnlySpan<byte> payload, TimerItemLength timerLength)
    {
        var items = new List<EventItem>();
        if (payload.IsEmpty)
        {
            return items;
        }
        var end = Math.Min(payload[0], payload.Length);
        var remaining = end > 1 ? payload[1..end] : [];
        while (!remaining.IsEmpty && DataLength(remaining[0], timerLength) is { } size)
        {
            var data = remaining[1..];
            if (data.Length < size || !TryRead(remaining[0], data[..size], items))
            {
                break;
            }
            remaining = remaining[(1 + size)..];
        }
        return items;
    }

    /// <summary>
    /// Encodes items as the payload of an event message, including the leading length byte. The SDK
    /// never sends this payload to a scale. The simulated scale uses it to produce the messages a
    /// real scale sends.
    /// </summary>
    /// <param name="items">The items, in order. Reserved flag bits are written as zero.</param>
    /// <returns>The payload. The length byte saturates at 255.</returns>
    public static byte[] Payload(IEnumerable<EventItem> items)
    {
        var body = items.SelectMany(Bytes).ToArray();
        return [(byte)Math.Min(body.Length + 1, byte.MaxValue), .. body];
    }

    /// <summary>Encodes one item as its id byte followed by its data.</summary>
    private static byte[] Bytes(EventItem item)
    {
        switch (item)
        {
            case EventItem.WeightItem { Reading: var reading }:
                var flags = (byte)((reading.IsStable ? 0 : ChangingFlag) | (reading.IsNegative ? NegativeFlag : 0));
                var value = BitConverter.GetBytes(reading.RawValue);
                if (!BitConverter.IsLittleEndian)
                {
                    Array.Reverse(value);
                }
                return [WeightId, .. value, reading.DecimalPlaces, flags];
            case EventItem.BatteryItem { Percent: var percent }:
                return [BatteryId, percent];
            case EventItem.TimerItem { Reading: var timer }:
                byte[] state = timer.State is { } known ? [StateByte(known)] : [];
                return [TimerId, timer.Minutes, timer.Seconds, timer.Tenths, .. state];
            default:
                throw new ArgumentException($"Unknown event item {item}.", nameof(item));
        }
    }

    /// <summary>The data length of an item, or <see langword="null"/> when the id is not understood.</summary>
    private static int? DataLength(byte id, TimerItemLength timerLength) => id switch
    {
        WeightId => WeightLength,
        BatteryId => BatteryLength,
        TimerId => (int)timerLength,
        KeyId => KeyLength,
        AcknowledgementId => AcknowledgementLength,
        _ => null,
    };

    /// <summary>
    /// Decodes one item from data of the correct length and adds what it reports, which is nothing
    /// for a key or an acknowledgement item.
    /// </summary>
    /// <returns><see langword="false"/> when the content of the item is not valid.</returns>
    private static bool TryRead(byte id, ReadOnlySpan<byte> data, List<EventItem> items)
    {
        switch (id)
        {
            case WeightId:
                if (Weight(data) is not { } weight)
                {
                    return false;
                }
                items.Add(new EventItem.WeightItem(weight));
                return true;
            case BatteryId:
                items.Add(new EventItem.BatteryItem(data[0]));
                return true;
            case TimerId:
                var state = data.Length > TimerStateIndex ? State(data[TimerStateIndex]) : null;
                items.Add(new EventItem.TimerItem(new TimerReading(data[0], data[1], data[2], state)));
                return true;
            default:
                return true;
        }
    }

    /// <summary>Decodes the data of a weight item, or returns <see langword="null"/> if it has too many decimal places.</summary>
    private static WeightReading? Weight(ReadOnlySpan<byte> data)
    {
        var decimalPlaces = data[WeightDecimalPlacesIndex];
        if (decimalPlaces > WeightReading.MaxDecimalPlaces)
        {
            return null;
        }
        uint rawValue = 0;
        for (var index = WeightValueLength - 1; index >= 0; index--)
        {
            rawValue = (rawValue << 8) | data[index];
        }
        var flags = data[WeightFlagsIndex];
        return new WeightReading(rawValue, decimalPlaces, (flags & ChangingFlag) == 0, (flags & NegativeFlag) != 0);
    }

    /// <summary>The timer state of a state byte, or <see langword="null"/> for a value this SDK does not know.</summary>
    /// <param name="value">The state byte.</param>
    /// <returns>The state.</returns>
    public static TimerState? State(byte value) => value switch
    {
        0x00 => TimerState.Ready,
        0x01 => TimerState.Running,
        0x02 => TimerState.Stopped,
        _ => null,
    };

    /// <summary>The state byte of a timer state.</summary>
    /// <param name="state">The state.</param>
    /// <returns>The byte.</returns>
    public static byte StateByte(TimerState state) => state switch
    {
        TimerState.Ready => 0x00,
        TimerState.Running => 0x01,
        _ => 0x02,
    };
}
