using Acaia.Sdk.Protocol;

namespace Acaia.Sdk.Tests;

/// <summary>Frames a scale sends, built from payloads in the shared vectors.</summary>
internal static class SampleFrames
{
    /// <summary>An event message with a stable weight of 2.6 g and a timer at zero in the ready state.</summary>
    public static byte[] Event { get; } = new Frame(
        MessageType.Event,
        [0x0D, 0x05, 0x1A, 0x00, 0x00, 0x00, 0x01, 0x0C, 0x07, 0x00, 0x00, 0x00, 0x00]).Bytes;

    /// <summary>A status message with a battery level of 100 %.</summary>
    public static byte[] Status { get; } = new Frame(MessageType.Status, [0x03, 0x64, 0x01]).Bytes;

    /// <summary>The weight item of <see cref="Event"/>.</summary>
    public static WeightReading Weight { get; } = new(26, 1, IsStable: true, IsNegative: false);

    /// <summary>The timer item of <see cref="Event"/>.</summary>
    public static TimerReading Timer { get; } = new(0, 0, 0, TimerState.Ready);

    /// <summary>A status message with only a battery level.</summary>
    public static byte[] StatusWithBattery(byte percent) => new Frame(MessageType.Status, [0x02, percent]).Bytes;
}
