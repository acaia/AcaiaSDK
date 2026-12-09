using Acaia.Sdk.Protocol;
using Acaia.Sdk.Session;

namespace Acaia.Sdk.Tests;

/// <summary>The parts of the session that depend on the model: decimal places, the status unit, and the timer message.</summary>
public sealed class SessionCoreModelTests
{
    /// <summary>A weight item with the value 1234, one decimal place, stable and positive.</summary>
    private static readonly byte[] WeightFrame = new Frame(MessageType.Event, [0x08, 0x05, 0xD2, 0x04, 0x00, 0x00, 0x01, 0x00]).Bytes;

    /// <summary>An event message with a timer item of 3 bytes: 0 minutes, 8.5 seconds.</summary>
    private static readonly byte[] ShortTimerEvent = new Frame(MessageType.Event, [0x05, 0x07, 0x00, 0x08, 0x05]).Bytes;

    private static SessionCore Started(ScaleModel model)
    {
        var session = new SessionCore(model);
        session.Start(0);
        return session;
    }

    /// <summary>A status message with a battery level of 90 % and the given unit byte.</summary>
    private static byte[] StatusFrame(byte unit) => new Frame(MessageType.Status, [0x03, 0x5A, unit]).Bytes;

    /// <summary>The effects of a status message with a battery level of 90 % and the given unit.</summary>
    private static SessionEffect[] StatusEffects(WeightUnit? unit) =>
        [Effects.Battery(90), Effects.Status(new StatusReading(90, unit))];

    /// <summary>The reading of <see cref="WeightFrame"/> with the given number of decimal places.</summary>
    private static SessionEffect Reading(byte decimalPlaces) =>
        Effects.Weight(new WeightReading(1234, decimalPlaces, IsStable: true, IsNegative: false));

    /// <summary>A timer message from the scale, with the given action byte.</summary>
    private static byte[] TimerMessage(byte action) => new Frame(MessageType.Timer, [0x09, action]).Bytes;

    /// <summary>The timer item of <see cref="ShortTimerEvent"/>, with a state.</summary>
    private static SessionEffect ShortTimer(TimerState? state) => Effects.Timer(new TimerReading(0, 8, 5, state));

    /// <summary>
    /// Cinco and Pyxis send a wrong number of decimal places. The unit of the last status message
    /// gives the right one: 2 for grams, 4 for ounces. Before a status message, grams.
    /// </summary>
    [Theory]
    [InlineData("Cinco")]
    [InlineData("Pyxis")]
    public void WeightDecimalPlacesFollowTheStatusUnit(string model)
    {
        var session = Started(Enum.Parse<ScaleModel>(model));
        Assert.Equal([Reading(2)], session.Receive(WeightFrame, 10));
        Assert.Equal(StatusEffects(WeightUnit.Ounces), session.Receive(StatusFrame(5), 20));
        Assert.Equal([Reading(4)], session.Receive(WeightFrame, 30));
        Assert.Equal(StatusEffects(WeightUnit.Grams), session.Receive(StatusFrame(2), 40));
        Assert.Equal([Reading(2)], session.Receive(WeightFrame, 50));
    }

    [Theory]
    [InlineData("PearlS")]
    [InlineData("Umbra")]
    [InlineData("Onyx")]
    public void OtherModelsKeepTheDecimalPlacesOfTheWeightItem(string model)
    {
        var session = Started(Enum.Parse<ScaleModel>(model));
        session.Receive(StatusFrame(5), 10);
        Assert.Equal([Reading(1)], session.Receive(WeightFrame, 20));
    }

    /// <summary>Cosmo, Pyxis2, and Umbra hold the unit at byte 4 of the status message, not at byte 2.</summary>
    [Theory]
    [InlineData("Cosmo")]
    [InlineData("Pyxis2")]
    [InlineData("Umbra")]
    [InlineData("Other")]
    public void StatusUnitIsReadAtByteFour(string model)
    {
        var session = Started(Enum.Parse<ScaleModel>(model));
        var frame = new Frame(MessageType.Status, [0x05, 0x5A, 0x02, 0x01, 0x05]).Bytes;
        Assert.Equal(StatusEffects(WeightUnit.Ounces), session.Receive(frame, 10));
    }

    [Fact]
    public void Pyxis2TimerMessageSetsTheTimerState()
    {
        var session = Started(ScaleModel.Pyxis2);
        Assert.Equal([ShortTimer(null)], session.Receive(ShortTimerEvent, 10));
        Assert.Equal([ShortTimer(TimerState.Running)], session.Receive(TimerMessage(0x00), 20));
        Assert.Equal([ShortTimer(TimerState.Running)], session.Receive(ShortTimerEvent, 30));
        Assert.Equal([ShortTimer(TimerState.Stopped)], session.Receive(TimerMessage(0x02), 40));
        Assert.Equal([ShortTimer(TimerState.Stopped)], session.Receive(ShortTimerEvent, 50));
        Assert.Equal([Effects.Timer(TimerReading.Zero)], session.Receive(TimerMessage(0x01), 60));
    }

    [Fact]
    public void Pyxis2TimerMessageBeforeTheFirstTimerItem()
    {
        var session = Started(ScaleModel.Pyxis2);
        Assert.Empty(session.Receive(TimerMessage(0x00), 10));
        Assert.Equal([ShortTimer(TimerState.Running)], session.Receive(ShortTimerEvent, 20));
    }

    /// <summary>
    /// The scale sends a timer message for a change made on the scale, so a command from the
    /// application makes the state unknown until the scale reports again.
    /// </summary>
    [Fact]
    public void ATimerCommandMakesThePyxis2TimerStateUnknown()
    {
        var session = Started(ScaleModel.Pyxis2);
        session.Receive(TimerMessage(0x00), 10);
        session.TimerCommand(TimerAction.Stop);
        Assert.Equal([ShortTimer(null)], session.Receive(ShortTimerEvent, 20));
        Assert.Equal([ShortTimer(TimerState.Stopped)], session.Receive(TimerMessage(0x02), 30));
    }

    [Fact]
    public void AnUnknownActionInATimerMessageIsIgnored()
    {
        var session = Started(ScaleModel.Pyxis2);
        session.Receive(TimerMessage(0x00), 10);
        Assert.Empty(session.Receive(TimerMessage(0x7F), 20));
        Assert.Equal([ShortTimer(TimerState.Running)], session.Receive(ShortTimerEvent, 30));
    }

    /// <summary>Only Pyxis2 sends the timer message. On another model it reports nothing, and it still counts as a frame.</summary>
    [Theory]
    [InlineData("Pearl")]
    [InlineData("Lunar")]
    [InlineData("Onyx")]
    [InlineData("Umbra")]
    public void TheTimerMessageIsIgnoredOnOtherModels(string model)
    {
        var session = Started(Enum.Parse<ScaleModel>(model));
        session.Advance(150);
        Assert.Equal([Effects.Ready], session.Receive(TimerMessage(0x00), 200));
        // The frame resets the liveness check and ends the identify retries.
        Assert.Equal(5_200, session.NextDeadline);
    }
}
