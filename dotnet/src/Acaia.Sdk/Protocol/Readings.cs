namespace Acaia.Sdk.Protocol;

/// <summary>A weight item from an event message. See section 6.2 of the Acaia Open Protocol.</summary>
/// <param name="RawValue">The unsigned integer value the scale sent.</param>
/// <param name="DecimalPlaces">The number of decimal places in <paramref name="RawValue"/>.</param>
/// <param name="IsStable">Whether the weight has settled.</param>
/// <param name="IsNegative">Whether the weight is below zero.</param>
internal readonly record struct WeightReading(uint RawValue, byte DecimalPlaces, bool IsStable, bool IsNegative)
{
    /// <summary>The largest number of decimal places a valid weight item can have.</summary>
    public const byte MaxDecimalPlaces = 5;

    /// <summary>The number of decimal places from which a reading is in ounces.</summary>
    private const byte OuncesDecimalPlaces = 3;

    /// <summary>The decimal places of a weight in grams on Cinco and Pyxis.</summary>
    private const byte StatusGramsDecimalPlaces = 2;

    /// <summary>The decimal places of a weight in ounces on Cinco and Pyxis.</summary>
    private const byte StatusOuncesDecimalPlaces = 4;

    /// <summary>The unit, which the scale indicates through the number of decimal places.</summary>
    public WeightUnit Unit => DecimalPlaces >= OuncesDecimalPlaces ? WeightUnit.Ounces : WeightUnit.Grams;

    /// <summary>The signed weight in <see cref="Unit"/>, exact, with its decimal places. A zero weight is never negative.</summary>
    public decimal Value => new(unchecked((int)RawValue), 0, 0, IsNegative && RawValue != 0, DecimalPlaces);

    /// <summary>
    /// Returns this reading with the decimal places that Cinco and Pyxis use for a unit. These two
    /// models send a wrong number of decimal places in the weight item. The unit in their status
    /// message gives the right one. See section 6.7 of the Acaia Open Protocol.
    /// </summary>
    /// <param name="statusUnit">The unit from the last status message.</param>
    /// <returns>The corrected reading.</returns>
    public WeightReading WithDecimalPlacesFor(WeightUnit statusUnit) => this with
    {
        DecimalPlaces = statusUnit == WeightUnit.Ounces ? StatusOuncesDecimalPlaces : StatusGramsDecimalPlaces,
    };
}

/// <summary>A timer item from an event message. See section 6.3 of the Acaia Open Protocol.</summary>
/// <param name="Minutes">Whole minutes elapsed.</param>
/// <param name="Seconds">Seconds elapsed within the current minute.</param>
/// <param name="Tenths">Tenths of a second elapsed within the current second.</param>
/// <param name="State">
/// The timer state. <see langword="null"/> when the scale model sends no state byte, and also when
/// the state byte holds a value this SDK does not know.
/// </param>
internal readonly record struct TimerReading(byte Minutes, byte Seconds, byte Tenths, TimerState? State)
{
    /// <summary>A timer at zero in the ready state.</summary>
    public static TimerReading Zero { get; } = new(0, 0, 0, TimerState.Ready);

    /// <summary>The elapsed time in tenths of a second.</summary>
    public int ElapsedTenths => ((Minutes * 60) + Seconds) * 10 + Tenths;

    /// <summary>Returns this reading with another state.</summary>
    /// <param name="state">The state.</param>
    /// <returns>The reading.</returns>
    public TimerReading WithState(TimerState? state) => this with { State = state };
}

/// <summary>What a status message reports.</summary>
/// <param name="BatteryPercent">The battery level as a percentage.</param>
/// <param name="Unit">
/// The unit the scale is set to, or <see langword="null"/> when the model does not report it or the
/// payload is too short to contain it.
/// </param>
internal readonly record struct StatusReading(byte BatteryPercent, WeightUnit? Unit);

/// <summary>One item of an event message.</summary>
internal abstract record EventItem
{
    private EventItem()
    {
    }

    /// <summary>The current weight.</summary>
    /// <param name="Reading">The weight.</param>
    public sealed record WeightItem(WeightReading Reading) : EventItem;

    /// <summary>The battery level as a percentage.</summary>
    /// <param name="Percent">The level.</param>
    public sealed record BatteryItem(byte Percent) : EventItem;

    /// <summary>The current timer value.</summary>
    /// <param name="Reading">The timer.</param>
    public sealed record TimerItem(TimerReading Reading) : EventItem;
}
