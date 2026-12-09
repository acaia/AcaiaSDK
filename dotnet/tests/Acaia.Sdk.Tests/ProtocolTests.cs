using Acaia.Sdk.Protocol;

namespace Acaia.Sdk.Tests;

/// <summary>One case of <c>protocol/vectors/checksum.json</c>.</summary>
public sealed record ChecksumCase(string Name, string Payload, string Checksum);

/// <summary>One case of <c>protocol/vectors/commands.json</c>.</summary>
public sealed record CommandCase(string Name, string Type, string Payload, string Frame);

public sealed class ChecksumTests
{
    private const string File = "checksum.json";

    public static TheoryData<string> Cases => Vectors.Names(File);

    [Fact]
    public void VectorFileIsLoaded() => Assert.True(Vectors.Load<ChecksumCase>(File).Count >= 10);

    [Theory]
    [MemberData(nameof(Cases))]
    public void MatchesTheSharedVectors(string name)
    {
        var vector = Vectors.Case<ChecksumCase>(File, name, c => c.Name);
        Assert.Equal(Vectors.Bytes(vector.Checksum), Checksum.Of(Vectors.Bytes(vector.Payload)).Bytes);
    }
}

public sealed class CommandTests
{
    private const string File = "commands.json";

    /// <summary>The command each vector name refers to.</summary>
    private static readonly Dictionary<string, Command> Commands = new()
    {
        ["heartbeat"] = Command.Heartbeat,
        ["identify"] = Command.Identify,
        ["notification_request"] = Command.NotificationRequest,
        ["notification_request_weight_0_5_s"] = Command.IntervalsRequest(5, 2, 5),
        ["notification_request_timer_0_2_s"] = Command.IntervalsRequest(1, 2, 2),
        ["notification_request_battery_60_s"] = Command.IntervalsRequest(1, 6, 5),
        ["tare"] = Command.Tare,
        ["timer_start"] = Command.Timer(TimerAction.Start),
        ["timer_reset"] = Command.Timer(TimerAction.Reset),
        ["timer_stop"] = Command.Timer(TimerAction.Stop),
        ["timer_stop_counter_05"] = Command.Timer(TimerAction.Stop, 0x05),
        ["timer_reset_counter_06"] = Command.Timer(TimerAction.Reset, 0x06),
        ["timer_start_counter_ff"] = Command.Timer(TimerAction.Start, 0xFF),
        ["status_request"] = Command.StatusRequest,
    };

    public static TheoryData<string> Cases => Vectors.Names(File);

    /// <summary>The vector file names every command the SDK can send, and nothing else.</summary>
    [Fact]
    public void VectorFileCoversEveryCommand() =>
        Assert.Equal(Commands.Keys.Order(), Vectors.Load<CommandCase>(File).Select(c => c.Name).Order());

    /// <summary>Every command encodes to the type, payload, and frame bytes in its vector.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void EncodesToTheSharedVectors(string name)
    {
        var vector = Vectors.Case<CommandCase>(File, name, c => c.Name);
        var frame = Commands[name].Frame;
        Assert.Equal(Vectors.Bytes(vector.Type), new[] { frame.Type });
        Assert.Equal(Vectors.Bytes(vector.Payload), frame.Payload.ToArray());
        Assert.Equal(Vectors.Bytes(vector.Frame), frame.Bytes);
    }

    [Fact]
    public void StandardIntervalsEqualTheNotificationRequest() =>
        Assert.Equal(Command.NotificationRequest.Frame, Command.FromIntervals(EventIntervals.Standard).Frame);

    /// <summary>Seconds become tenths of a second for the weight and the timer, and tens of seconds for the battery.</summary>
    [Fact]
    public void IntervalsInSecondsBecomeProtocolUnits()
    {
        var intervals = new EventIntervals(TimeSpan.FromSeconds(0.1), TimeSpan.FromSeconds(0.2), TimeSpan.FromSeconds(20));
        Assert.Equal(Command.IntervalsRequest(1, 2, 2), Command.FromIntervals(intervals));
        var slow = new EventIntervals(TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(60));
        Assert.Equal(Command.IntervalsRequest(5, 6, 10), Command.FromIntervals(slow));
    }

    /// <summary>An interval is rounded to its unit and kept between 1 and 255 units.</summary>
    [Theory]
    [InlineData(0.1, 0.1, 1)]
    [InlineData(0.5, 0.1, 5)]
    [InlineData(0.26, 0.1, 3)]
    [InlineData(0.2, 0.1, 2)]
    [InlineData(25.5, 0.1, 255)]
    [InlineData(0.0, 0.1, 1)]
    [InlineData(-3.0, 0.1, 1)]
    [InlineData(0.04, 0.1, 1)]
    [InlineData(100.0, 0.1, 255)]
    [InlineData(double.NaN, 0.1, 1)]
    [InlineData(double.PositiveInfinity, 0.1, 255)]
    [InlineData(20.0, 10.0, 2)]
    [InlineData(4.0, 10.0, 1)]
    [InlineData(2_550.0, 10.0, 255)]
    [InlineData(9_999.0, 10.0, 255)]
    public void AnIntervalIsRoundedAndKeptInRange(double seconds, double unit, byte expected) =>
        Assert.Equal(expected, Command.IntervalByte(seconds, unit));

    /// <summary>No command is longer than one write at the default ATT MTU.</summary>
    [Fact]
    public void EveryCommandFitsIn20Bytes() =>
        Assert.All(Commands.Values, command => Assert.True(command.Frame.Bytes.Length <= 20));
}
