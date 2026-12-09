using Acaia.Sdk.Protocol;
using Acaia.Sdk.Session;
using Microsoft.Extensions.Time.Testing;

namespace Acaia.Sdk.Tests;

/// <summary>
/// The timing of a connection with the standard time constants, in virtual time. Nothing can happen
/// before its deadline, so the lower bounds are exact. The test moves the clock in steps while the
/// SDK's tasks run on the thread pool, so the upper bounds allow for a few steps of lag.
/// </summary>
public sealed class AcaiaScaleTimingTests
{
    /// <summary>How far past its deadline, in virtual milliseconds, a step of the session may be observed.</summary>
    private const long Lag = 250;

    private readonly FakeLink link = new();
    private readonly FakeTimeProvider time = new();
    private readonly long start;

    public AcaiaScaleTimingTests() => start = time.GetTimestamp();

    /// <summary>Connects a scale that answered with one event message at time 0.</summary>
    private async Task<AcaiaScale> ConnectedScale(DiscoveredScale? discovered = null)
    {
        var scale = TestScales.Create(link, SessionTiming.Standard, discovered, time);
        link.Push(SampleFrames.Event);
        await time.RunUntil(scale.StartAsync(CancellationToken.None));
        return scale;
    }

    /// <summary>The milliseconds of virtual time since the test started.</summary>
    private long Elapsed => (long)time.GetElapsedTime(start).TotalMilliseconds;

    [Fact]
    public async Task TheConnectionCompletesAfterTheNotificationRequest()
    {
        await using var scale = await ConnectedScale();
        Assert.InRange(Elapsed, 150, 150 + Lag);
        Assert.True(await Async.Eventually(() => link.WriteCount(Command.NotificationRequest.Bytes()) == 1));
        Assert.Equal(1, link.WriteCount(Command.Identify.Bytes()));
    }

    [Fact]
    public async Task TheHeartbeatIsSentEveryTwoSecondsToTheOriginalPearl()
    {
        await using var scale = await ConnectedScale(TestScales.OriginalPearl);
        var heartbeat = Command.Heartbeat.Bytes();
        await time.AdvanceUntil(() => Elapsed >= 1_990);
        Assert.Equal(1, link.WriteCount(heartbeat));
        await time.AdvanceUntil(() => link.WriteCount(heartbeat) == 2);
        Assert.InRange(Elapsed, 2_000, 2_000 + Lag);
    }

    [Fact]
    public async Task FiveSecondsOfSilenceEndTheConnection()
    {
        await using var scale = await ConnectedScale();
        var lost = Async.FirstAsync(scale.ConnectionStates(), state => !state.IsConnected);
        await time.RunUntil(lost);
        Assert.Equal(ConnectionState.Disconnected(DisconnectReason.ConnectionLost), await lost);
        Assert.InRange(Elapsed, 5_000, 5_000 + Lag);
        Assert.True(await Async.Eventually(() => link.IsClosed));
    }

    [Fact]
    public async Task DataKeepsTheConnectionAlive()
    {
        await using var scale = await ConnectedScale();
        for (var second = 1; second <= 12; second++)
        {
            await time.AdvanceUntil(() => Elapsed >= second * 1_000);
            link.Push(SampleFrames.Event);
        }
        Assert.True(scale.IsConnected);
        Assert.Equal(0, link.WriteCount(Command.Heartbeat.Bytes()));
    }

    /// <summary>
    /// The time between two timer commands is counted in full, also when the first one is written
    /// between two milliseconds. A clock read in whole milliseconds would write the second one early.
    /// </summary>
    [Fact]
    public async Task TheSpacingOfTimerCommandsIsNotShortenedByRounding()
    {
        await using var scale = await ConnectedScale();
        var stop = Command.Timer(TimerAction.Stop, 0).Bytes();
        var reset = Command.Timer(TimerAction.Reset, 1).Bytes();
        Assert.Equal(0, time.GetElapsedTime(start).Ticks % TimeSpan.TicksPerMillisecond);

        // The first timer command is written 0.9 ms after a whole millisecond. Commands are written
        // in order, so the tare that follows shows that the SDK has noted the time of that write.
        time.Advance(TimeSpan.FromMicroseconds(900));
        await scale.StopTimerAsync();
        await scale.TareAsync();
        Assert.True(await Async.Eventually(() => link.Wrote(Command.Tare.Bytes())));
        Assert.Equal(1, link.WriteCount(stop));

        // 249.1 ms after the first command, the clock shows 250 whole milliseconds more than it did then.
        time.Advance(TimeSpan.FromMicroseconds(100));
        await scale.ResetTimerAsync();
        time.Advance(TimeSpan.FromMilliseconds(249));
        await Task.Delay(100);
        Assert.Equal(0, link.WriteCount(reset));

        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(await Async.Eventually(() => link.WriteCount(reset) == 1));
    }
}
