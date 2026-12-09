using System.Text;

namespace Acaia.Sdk.Protocol;

/// <summary>What a timer command asks the scale to do.</summary>
internal enum TimerAction : byte
{
    /// <summary>Start counting.</summary>
    Start = 0x00,

    /// <summary>Return to zero and to the ready state.</summary>
    Reset = 0x01,

    /// <summary>Stop counting and keep the value.</summary>
    Stop = 0x02,
}

/// <summary>The kinds of command an application sends.</summary>
internal enum CommandKind
{
    /// <summary>Tells the scale the application is still connected. Sent every 2 seconds.</summary>
    Heartbeat,

    /// <summary>Identifies the application to the scale.</summary>
    Identify,

    /// <summary>Sets the current weight as zero.</summary>
    Tare,

    /// <summary>The notification request: asks the scale to send event messages at given intervals.</summary>
    EventIntervals,

    /// <summary>Starts, stops, or resets the timer.</summary>
    Timer,

    /// <summary>Asks the scale to send a status message.</summary>
    StatusRequest,
}

/// <summary>
/// A command an application sends to a scale. These are the only messages the SDK sends. See
/// section 5 of the Acaia Open Protocol.
/// </summary>
internal readonly record struct Command
{
    /// <summary>The identification string every application sends.</summary>
    private static readonly byte[] Identity = Encoding.ASCII.GetBytes("012345678901234");

    /// <summary>The constant payload of the heartbeat.</summary>
    private static readonly byte[] HeartbeatPayload = [0x02, 0x00];

    /// <summary>The first payload byte of the tare and status request commands. It is always zero.</summary>
    private const byte LeadingByte = 0x00;

    /// <summary>The unit of the weight and timer intervals, in seconds.</summary>
    private const double TenthOfSecond = 0.1;

    /// <summary>The unit of the battery interval, in seconds.</summary>
    private const double TenSeconds = 10.0;

    private Command(CommandKind kind, TimerAction action = TimerAction.Start, byte counter = 0, byte weight = 0, byte battery = 0, byte timer = 0)
    {
        Kind = kind;
        Action = action;
        Counter = counter;
        WeightUnits = weight;
        BatteryUnits = battery;
        TimerUnits = timer;
    }

    /// <summary>The kind of the command.</summary>
    public CommandKind Kind { get; }

    /// <summary>A timer command: what the timer is to do.</summary>
    public TimerAction Action { get; }

    /// <summary>A timer command: the first payload byte, which goes up by one with every timer command.</summary>
    public byte Counter { get; }

    /// <summary>A notification request: the weight interval in tenths of a second.</summary>
    public byte WeightUnits { get; }

    /// <summary>A notification request: the battery interval in tens of seconds.</summary>
    public byte BatteryUnits { get; }

    /// <summary>A notification request: the timer interval in tenths of a second.</summary>
    public byte TimerUnits { get; }

    /// <summary>The heartbeat command.</summary>
    public static Command Heartbeat { get; } = new(CommandKind.Heartbeat);

    /// <summary>The identify command.</summary>
    public static Command Identify { get; } = new(CommandKind.Identify);

    /// <summary>The tare command.</summary>
    public static Command Tare { get; } = new(CommandKind.Tare);

    /// <summary>The status request command.</summary>
    public static Command StatusRequest { get; } = new(CommandKind.StatusRequest);

    /// <summary>
    /// The notification request with the standard intervals: the weight every 0.1 seconds, the
    /// battery level every 20 seconds, and the timer every 0.5 seconds.
    /// </summary>
    public static Command NotificationRequest { get; } = FromIntervals(EventIntervals.Standard);

    /// <summary>A timer command.</summary>
    /// <param name="action">What the timer is to do.</param>
    /// <param name="counter">The first payload byte.</param>
    /// <returns>The command.</returns>
    public static Command Timer(TimerAction action, byte counter = 0) => new(CommandKind.Timer, action, counter);

    /// <summary>A notification request for intervals in the units of the protocol.</summary>
    /// <param name="weight">The weight interval in tenths of a second.</param>
    /// <param name="battery">The battery interval in tens of seconds.</param>
    /// <param name="timer">The timer interval in tenths of a second.</param>
    /// <returns>The command.</returns>
    public static Command IntervalsRequest(byte weight, byte battery, byte timer) =>
        new(CommandKind.EventIntervals, weight: weight, battery: battery, timer: timer);

    /// <summary>The command that asks for event messages at the given intervals.</summary>
    /// <param name="intervals">The intervals. Each one is rounded to its unit and kept between 1 and 255 units.</param>
    /// <returns>The command.</returns>
    public static Command FromIntervals(EventIntervals intervals) => IntervalsRequest(
        IntervalByte(intervals.Weight.TotalSeconds, TenthOfSecond),
        IntervalByte(intervals.Battery.TotalSeconds, TenSeconds),
        IntervalByte(intervals.Timer.TotalSeconds, TenthOfSecond));

    /// <summary>Converts an interval in seconds to a number of units.</summary>
    /// <param name="seconds">The interval. It is rounded to a whole number of units, halves away from zero.</param>
    /// <param name="unit">The length of one unit in seconds.</param>
    /// <returns>The units, kept between 1 and 255. A value that is not a number gives 1.</returns>
    public static byte IntervalByte(double seconds, double unit)
    {
        var units = Math.Round(seconds / unit, MidpointRounding.AwayFromZero);
        if (!(units >= 1))
        {
            return 1;
        }
        return units >= byte.MaxValue ? byte.MaxValue : (byte)units;
    }

    /// <summary>The frame to write to the scale for this command.</summary>
    public Frame Frame => Kind switch
    {
        CommandKind.Heartbeat => new Frame(MessageType.Heartbeat, HeartbeatPayload),
        CommandKind.Identify => new Frame(MessageType.Identify, Identity),
        CommandKind.EventIntervals => new Frame(
            MessageType.Event,
            [0x09, 0x00, WeightUnits, 0x01, BatteryUnits, 0x02, TimerUnits, 0x03, 0x04]),
        CommandKind.Tare => new Frame(MessageType.Tare, [LeadingByte]),
        CommandKind.Timer => new Frame(MessageType.Timer, [Counter, (byte)Action]),
        _ => new Frame(MessageType.StatusRequest, [LeadingByte]),
    };

    /// <inheritdoc/>
    public override string ToString() => Kind switch
    {
        CommandKind.Timer => $"timer({Action}, counter: {Counter})",
        CommandKind.EventIntervals => $"eventIntervals(weight: {WeightUnits}, battery: {BatteryUnits}, timer: {TimerUnits})",
        _ => Kind.ToString(),
    };
}
