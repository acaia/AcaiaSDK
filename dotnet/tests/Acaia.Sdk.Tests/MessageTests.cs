using System.Globalization;
using Acaia.Sdk.Protocol;

namespace Acaia.Sdk.Tests;

/// <summary>One entry of <c>items</c> in <c>protocol/vectors/events.json</c>.</summary>
public sealed record EventItemCase(
    string Kind,
    string? Value,
    uint? Raw,
    byte? Decimals,
    string? Unit,
    bool? Stable,
    bool? Negative,
    byte? Minutes,
    byte? Seconds,
    byte? Tenths,
    string? State,
    byte? Percent);

/// <summary>One case of <c>protocol/vectors/events.json</c>.</summary>
public sealed record EventCase(string Name, string Payload, int TimerLength, List<EventItemCase> Items);

/// <summary>One case of <c>protocol/vectors/status.json</c>.</summary>
public sealed record StatusCase(string Name, string Payload, byte? Battery, int? UnitOffset, string? Unit);

public sealed class EventMessageTests
{
    private const string File = "events.json";

    public static TheoryData<string> Cases => Vectors.Names(File);

    private static string UnitName(WeightUnit unit) => unit == WeightUnit.Ounces ? "oz" : "g";

    /// <summary>Checks one decoded item against its vector entry.</summary>
    private static void AssertMatch(EventItemCase expected, EventItem item)
    {
        switch (item)
        {
            case EventItem.WeightItem { Reading: var weight }:
                Assert.Equal("weight", expected.Kind);
                Assert.Equal(expected.Raw, weight.RawValue);
                Assert.Equal(expected.Decimals, weight.DecimalPlaces);
                Assert.Equal(expected.Stable, weight.IsStable);
                Assert.Equal(expected.Negative, weight.IsNegative);
                Assert.Equal(expected.Unit, UnitName(weight.Unit));
                Assert.Equal(decimal.Parse(expected.Value!, CultureInfo.InvariantCulture), weight.Value);
                Assert.Equal(expected.Value, weight.Value.ToString(CultureInfo.InvariantCulture));
                break;
            case EventItem.TimerItem { Reading: var timer }:
                Assert.Equal("timer", expected.Kind);
                Assert.Equal(expected.Minutes, timer.Minutes);
                Assert.Equal(expected.Seconds, timer.Seconds);
                Assert.Equal(expected.Tenths, timer.Tenths);
                Assert.Equal(expected.State, timer.State?.ToString().ToLowerInvariant());
                break;
            case EventItem.BatteryItem { Percent: var percent }:
                Assert.Equal("battery", expected.Kind);
                Assert.Equal(expected.Percent, percent);
                break;
        }
    }

    [Fact]
    public void VectorFileIsLoaded() => Assert.True(Vectors.Load<EventCase>(File).Count >= 18);

    /// <summary>Every vector decodes to the expected items, in order.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void MatchesTheSharedVectors(string name)
    {
        var vector = Vectors.Case<EventCase>(File, name, c => c.Name);
        var items = EventMessage.Items(Vectors.Bytes(vector.Payload), (TimerItemLength)vector.TimerLength);
        Assert.Equal(vector.Items.Count, items.Count);
        foreach (var (expected, item) in vector.Items.Zip(items))
        {
            AssertMatch(expected, item);
        }
    }

    [Fact]
    public void TimerReadingReportsElapsedTenths() =>
        Assert.Equal(623, new TimerReading(1, 2, 3, TimerState.Running).ElapsedTenths);

    /// <summary>A state byte outside the documented values is reported as no state.</summary>
    [Fact]
    public void UnknownTimerStateDecodesAsNull() => Assert.Equal(
        [new EventItem.TimerItem(new TimerReading(0, 1, 2, null))],
        EventMessage.Items([0x06, 0x07, 0x00, 0x01, 0x02, 0x09], TimerItemLength.WithState));

    /// <summary>An empty payload and a zero-weight negative flag do not crash or produce a negative zero.</summary>
    [Fact]
    public void DegeneratePayloads()
    {
        Assert.Empty(EventMessage.Items([], TimerItemLength.WithState));
        var items = EventMessage.Items([0x08, 0x05, 0x00, 0x00, 0x00, 0x00, 0x01, 0x02], TimerItemLength.WithState);
        var weight = Assert.IsType<EventItem.WeightItem>(Assert.Single(items)).Reading;
        Assert.Equal(0m, weight.Value);
        Assert.False(decimal.IsNegative(weight.Value));
    }

    /// <summary>A weight item with more decimal places than the protocol allows is dropped, not reported as zero.</summary>
    [Theory]
    [InlineData(6)]
    [InlineData(38)]
    [InlineData(128)]
    [InlineData(129)]
    [InlineData(255)]
    public void WeightWithTooManyDecimalPlacesIsDropped(byte decimalPlaces) =>
        Assert.Empty(EventMessage.Items([0x08, 0x05, 0xE7, 0x03, 0x00, 0x00, decimalPlaces, 0x00], TimerItemLength.WithState));

    /// <summary>The largest value at the largest allowed number of decimal places is exact.</summary>
    [Fact]
    public void LargestWeightValueIsExact() => Assert.Equal(
        decimal.Parse("-42949.67295", CultureInfo.InvariantCulture),
        new WeightReading(uint.MaxValue, WeightReading.MaxDecimalPlaces, IsStable: true, IsNegative: true).Value);

    /// <summary>The encoders used by the simulator produce payloads the decoders read back.</summary>
    [Fact]
    public void EncodedPayloadsDecodeToTheSameItems()
    {
        EventItem[] items =
        [
            new EventItem.WeightItem(new WeightReading(123_456, 2, IsStable: false, IsNegative: true)),
            new EventItem.BatteryItem(42),
            new EventItem.TimerItem(new TimerReading(3, 59, 9, TimerState.Stopped)),
        ];
        Assert.Equal(items, EventMessage.Items(EventMessage.Payload(items), TimerItemLength.WithState));
        EventItem[] shortTimer = [new EventItem.TimerItem(new TimerReading(1, 2, 3, null))];
        Assert.Equal(shortTimer, EventMessage.Items(EventMessage.Payload(shortTimer), TimerItemLength.WithoutState));
        Assert.Equal((byte)87, StatusMessage.BatteryPercent(StatusMessage.Payload(87)));
    }
}

public sealed class StatusMessageTests
{
    private const string File = "status.json";

    public static TheoryData<string> Cases => Vectors.Names(File);

    private static StatusCase Load(string name) => Vectors.Case<StatusCase>(File, name, c => c.Name);

    [Fact]
    public void VectorFileIsLoaded() => Assert.True(Vectors.Load<StatusCase>(File).Count >= 3);

    /// <summary>Every vector yields the expected battery percentage.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void MatchesTheSharedVectors(string name)
    {
        var vector = Load(name);
        Assert.Equal(vector.Battery, StatusMessage.BatteryPercent(Vectors.Bytes(vector.Payload)));
    }

    /// <summary>Every vector that gives the position of the unit yields the expected unit, or none.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void UnitMatchesTheSharedVectors(string name)
    {
        var vector = Load(name);
        if (vector.UnitOffset is not { } offset)
        {
            return;
        }
        var unit = StatusMessage.Unit(Vectors.Bytes(vector.Payload), offset);
        Assert.Equal(vector.Unit, unit is null ? null : unit == WeightUnit.Ounces ? "oz" : "g");
    }

    /// <summary>A reading holds the battery level and the unit at the position of the model.</summary>
    [Fact]
    public void ReadingHoldsTheBatteryLevelAndTheUnit()
    {
        byte[] payload = [0x05, 0x5A, 0x05, 0x01, 0x02];
        Assert.Equal(new StatusReading(90, WeightUnit.Ounces), StatusMessage.Reading(payload, 2));
        Assert.Equal(new StatusReading(90, WeightUnit.Grams), StatusMessage.Reading(payload, 4));
        Assert.Equal(new StatusReading(90, null), StatusMessage.Reading(payload, null));
    }

    [Fact]
    public void PayloadWithoutABatteryByteGivesNoReading() => Assert.Null(StatusMessage.Reading([0x01], 2));

    [Fact]
    public void EmptyPayloadHasNoBatteryLevel() => Assert.Null(StatusMessage.BatteryPercent([]));

    [Fact]
    public void ShortPayloadHasNoUnit() => Assert.Null(StatusMessage.Unit([0x02, 0x5A], 2));
}
