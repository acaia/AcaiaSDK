using Acaia.Sdk.Protocol;

namespace Acaia.Sdk;

/// <summary>The unit of a weight reading.</summary>
public enum WeightUnit
{
    /// <summary>Grams.</summary>
    Grams,

    /// <summary>Ounces.</summary>
    Ounces,
}

/// <summary>The state of a scale's timer.</summary>
public enum TimerState
{
    /// <summary>The timer is at zero and not counting.</summary>
    Ready,

    /// <summary>The timer is counting.</summary>
    Running,

    /// <summary>The timer is not counting and keeps its value.</summary>
    Stopped,
}

/// <summary>A weight reading from a scale.</summary>
public sealed record Weight
{
    /// <summary>Creates a weight reading.</summary>
    /// <param name="value">The weight in <paramref name="unit"/>.</param>
    /// <param name="unit">The unit.</param>
    /// <param name="decimalPlaces">The number of digits after the decimal point.</param>
    /// <param name="isStable">Whether the weight has settled.</param>
    public Weight(decimal value, WeightUnit unit, int decimalPlaces, bool isStable)
    {
        Value = value;
        Unit = unit;
        DecimalPlaces = decimalPlaces;
        IsStable = isStable;
    }

    /// <summary>
    /// The weight in <see cref="Unit"/>. Negative when the load is below the tare point. The value
    /// carries the decimal places the scale reports, so <c>ToString()</c> shows them.
    /// </summary>
    public decimal Value { get; }

    /// <summary>The unit the scale is set to.</summary>
    public WeightUnit Unit { get; }

    /// <summary>The number of digits the scale reports after the decimal point.</summary>
    public int DecimalPlaces { get; }

    /// <summary><see langword="true"/> when the weight has settled, <see langword="false"/> while it is still changing.</summary>
    public bool IsStable { get; }

    /// <summary>The weight as a floating-point number, for arithmetic such as flow rate.</summary>
    public double DoubleValue => (double)Value;

    /// <summary>Converts a decoded weight item.</summary>
    internal static Weight From(WeightReading reading) =>
        new(reading.Value, reading.Unit, reading.DecimalPlaces, reading.IsStable);
}

/// <summary>The timer of a scale.</summary>
public sealed record ScaleTimer
{
    /// <summary>The length of one timer step in milliseconds.</summary>
    private const int MillisecondsPerTenth = 100;

    /// <summary>Creates a timer reading.</summary>
    /// <param name="elapsed">The elapsed time.</param>
    /// <param name="state">The timer state, or <see langword="null"/> when it is not known.</param>
    public ScaleTimer(TimeSpan elapsed, TimerState? state)
    {
        Elapsed = elapsed;
        State = state;
    }

    /// <summary>The elapsed time, with a resolution of 0.1 s.</summary>
    public TimeSpan Elapsed { get; }

    /// <summary>
    /// The timer state, or <see langword="null"/> when it is not known.
    /// </summary>
    /// <remarks>
    /// Onyx reports the state with every reading. Pyxis2 reports it when its timer changes on the
    /// scale itself, so the state is <see langword="null"/> before the first such change and again
    /// after each timer command of the application. The other models do not report it.
    /// </remarks>
    public TimerState? State { get; }

    /// <summary>Converts a decoded timer item.</summary>
    internal static ScaleTimer From(TimerReading reading) =>
        new(TimeSpan.FromMilliseconds(reading.ElapsedTenths * MillisecondsPerTenth), reading.State);
}

/// <summary>
/// The status of a scale. A scale sends its status from time to time, and after
/// <c>AcaiaScale.RequestStatusAsync</c>.
/// </summary>
public sealed record ScaleStatus
{
    /// <summary>The highest battery level, in percent.</summary>
    internal const int FullBattery = 100;

    /// <summary>Creates a status.</summary>
    /// <param name="batteryPercent">The battery level in percent.</param>
    /// <param name="unit">The unit the scale is set to, or <see langword="null"/> when it is not known.</param>
    public ScaleStatus(int batteryPercent, WeightUnit? unit)
    {
        BatteryPercent = batteryPercent;
        Unit = unit;
    }

    /// <summary>The battery level in percent, 0 to 100.</summary>
    public int BatteryPercent { get; }

    /// <summary>
    /// The unit the scale is set to, or <see langword="null"/> when the scale does not report it in
    /// its status. Onyx does not: read the unit from <see cref="Weight.Unit"/>.
    /// </summary>
    public WeightUnit? Unit { get; }

    /// <summary>Converts a decoded status message. A battery level above 100 % becomes 100 %.</summary>
    internal static ScaleStatus From(StatusReading reading) =>
        new(Math.Min((int)reading.BatteryPercent, FullBattery), reading.Unit);
}

/// <summary>
/// How often a scale reports the weight, the timer, and the battery level. See section 5.3 of the
/// Acaia Open Protocol.
/// </summary>
/// <remarks>
/// Not every model follows every interval: the rate of the updates shows what the connected scale
/// does. A value outside its range becomes the nearest end of the range when it is sent, and a value
/// between two steps is rounded.
/// </remarks>
public sealed record EventIntervals
{
    /// <summary>Creates the standard intervals: the weight every 0.1 s, the timer every 0.5 s, and the battery level every 20 s.</summary>
    public EventIntervals()
    {
    }

    /// <summary>Creates a set of intervals.</summary>
    /// <param name="weight">The time between two weight reports.</param>
    /// <param name="timer">The time between two timer reports.</param>
    /// <param name="battery">The time between two battery reports.</param>
    public EventIntervals(TimeSpan weight, TimeSpan timer, TimeSpan battery)
    {
        Weight = weight;
        Timer = timer;
        Battery = battery;
    }

    /// <summary>The time between two weight reports, from 0.1 to 25.5 seconds, in steps of 0.1 seconds.</summary>
    public TimeSpan Weight { get; init; } = TimeSpan.FromSeconds(0.1);

    /// <summary>The time between two timer reports, from 0.1 to 25.5 seconds, in steps of 0.1 seconds.</summary>
    public TimeSpan Timer { get; init; } = TimeSpan.FromSeconds(0.5);

    /// <summary>The time between two battery reports, from 10 to 2550 seconds, in steps of 10 seconds.</summary>
    public TimeSpan Battery { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// The intervals a new connection starts with: the weight every 0.1 seconds, the timer every 0.5
    /// seconds, and the battery level every 20 seconds.
    /// </summary>
    public static EventIntervals Standard { get; } = new();
}
