using Acaia.Sdk.Protocol;
using Acaia.Sdk.Session;
using Microsoft.Extensions.Logging.Abstractions;

namespace Acaia.Sdk.Tests;

/// <summary>Builds scales on a fake link.</summary>
internal static class TestScales
{
    /// <summary>
    /// Short time constants, with a liveness timeout long enough that a busy test machine does not
    /// trip it.
    /// </summary>
    public static readonly SessionTiming Fast = new(HeartbeatInterval: 100, NotificationRequestDelay: 20, LivenessTimeout: 30_000);

    /// <summary>A discovered Onyx.</summary>
    public static DiscoveredScale Onyx { get; } = new(0x0000_1234_5678_9ABC, "ACAIAM-O TEST", -40, ScaleModel.Onyx);

    /// <summary>A discovered original Pearl. Its name begins with `PROCHBT`, so it gets the heartbeat.</summary>
    public static DiscoveredScale OriginalPearl { get; } = new(0x0000_1234_5678_9ABD, "PROCHBT001", -40, ScaleModel.PearlOrLunar);

    /// <summary>The intervals that are 0.1 s for the weight, 0.2 s for the timer, and 20 s for the battery.</summary>
    public static EventIntervals Intervals { get; } =
        new(TimeSpan.FromSeconds(0.1), TimeSpan.FromSeconds(0.2), TimeSpan.FromSeconds(20));

    /// <summary>The notification request for <see cref="Intervals"/>.</summary>
    public static byte[] IntervalsFrame { get; } =
        [0xEF, 0xDD, 0x0C, 0x09, 0x00, 0x01, 0x01, 0x02, 0x02, 0x02, 0x03, 0x04, 0x12, 0x06];

    /// <summary>Creates a scale on a link that has not started.</summary>
    public static AcaiaScale Create(
        FakeLink link,
        SessionTiming? timing = null,
        DiscoveredScale? scale = null,
        TimeProvider? time = null) =>
        new(scale ?? Onyx, link, timing ?? Fast, time ?? TimeProvider.System, EventIntervals.Standard, NullLoggerFactory.Instance);

    /// <summary>The bytes of a command.</summary>
    public static byte[] Bytes(this Command command) => command.Frame.Bytes;
}

public sealed class AcaiaScaleTests
{
    private readonly FakeLink link = new();

    /// <summary>Creates a scale and completes the connection sequence.</summary>
    private async Task<AcaiaScale> ConnectedScale(DiscoveredScale? discovered = null)
    {
        var scale = TestScales.Create(link, scale: discovered);
        link.Push(SampleFrames.Event);
        await scale.StartAsync(CancellationToken.None);
        return scale;
    }

    [Fact]
    public async Task StartRunsTheConnectionSequence()
    {
        await using var scale = await ConnectedScale();
        byte[][] sequence = [Command.Identify.Bytes(), Command.NotificationRequest.Bytes()];
        Assert.True(await Async.Eventually(() => link.Writes.Take(2).SequenceEqual(sequence, ByteArrays.Comparer)));
        Assert.True(scale.IsConnected);
        Assert.Equal(ConnectionState.Connected, await Async.FirstAsync(scale.ConnectionStates()));
        Assert.Equal(TestScales.Onyx.Id, scale.Id);
        Assert.Equal("ACAIAM-O TEST", scale.Name);
    }

    [Fact]
    public async Task StartingTwiceFails()
    {
        await using var scale = await ConnectedScale();
        var error = await Assert.ThrowsAsync<AcaiaException>(() => scale.StartAsync(CancellationToken.None));
        Assert.Equal(AcaiaErrorKind.ConnectionFailed, error.Kind);
    }

    [Fact]
    public async Task StreamsDeliverWeightTimerAndBattery()
    {
        await using var scale = await ConnectedScale();
        link.Push(SampleFrames.Status);
        var weight = await Async.FirstAsync(scale.WeightUpdates());
        Assert.Equal(new Weight(2.6m, WeightUnit.Grams, 1, isStable: true), weight);
        Assert.Equal("2.6", weight.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(2.6, weight.DoubleValue);
        Assert.Equal(new ScaleTimer(TimeSpan.Zero, TimerState.Ready), await Async.FirstAsync(scale.TimerUpdates()));
        Assert.Equal(100, await Async.FirstAsync(scale.BatteryUpdates()));
    }

    [Fact]
    public async Task StatusStreamDeliversTheStatus()
    {
        await using var scale = await ConnectedScale();
        link.Push(SampleFrames.Status);
        Assert.Equal(new ScaleStatus(100, null), await Async.FirstAsync(scale.StatusUpdates()));
    }

    [Fact]
    public async Task StatusCarriesTheUnitOnModelsThatReportIt()
    {
        var pearlS = new DiscoveredScale(1, "PEARLS-1234", null, ScaleModel.PearlS);
        await using var scale = TestScales.Create(link, scale: pearlS);
        link.Push(SampleFrames.Event);
        await scale.StartAsync(CancellationToken.None);
        link.Push(new Frame(MessageType.Status, [0x03, 0x7F, 0x05]).Bytes);
        Assert.Equal(new ScaleStatus(100, WeightUnit.Ounces), await Async.FirstAsync(scale.StatusUpdates()));
    }

    [Fact]
    public async Task StatusRequestIsWrittenToTheScale()
    {
        await using var scale = await ConnectedScale();
        await scale.RequestStatusAsync();
        Assert.True(await Async.Eventually(() => link.Wrote(Command.StatusRequest.Bytes())));
    }

    [Fact]
    public async Task BatteryIsDeliveredOnChangeAndCappedAt100()
    {
        var scale = await ConnectedScale();
        var levels = Async.Collect(scale.BatteryUpdates());
        foreach (var percent in new byte[] { 80, 80, 79, 127, 100 })
        {
            link.Push(SampleFrames.StatusWithBattery(percent));
        }
        Assert.Equal(100, await Async.FirstAsync(scale.BatteryUpdates(), level => level == 100));
        await scale.DisconnectAsync();
        Assert.Equal([80, 79, 100], await levels);
    }

    /// <summary>The same level from an event message and then from a status message is delivered once.</summary>
    [Fact]
    public async Task BatteryIsDeduplicatedAcrossEventAndStatus()
    {
        var scale = await ConnectedScale();
        var levels = Async.Collect(scale.BatteryUpdates());
        link.Push(new Frame(MessageType.Event, [0x03, 0x06, 0x50]).Bytes);
        link.Push(SampleFrames.StatusWithBattery(80));
        link.Push(SampleFrames.StatusWithBattery(81));
        Assert.Equal(81, await Async.FirstAsync(scale.BatteryUpdates(), level => level == 81));
        await scale.DisconnectAsync();
        Assert.Equal([80, 81], await levels);
    }

    [Fact]
    public async Task CommandsAreWrittenToTheScale()
    {
        await using var scale = await ConnectedScale();
        await scale.TareAsync();
        await scale.StartTimerAsync();
        await scale.StopTimerAsync();
        await scale.ResetTimerAsync();
        // Each timer command carries the next value of the counter. Tare does not.
        byte[][] expected =
        [
            Command.Tare.Bytes(), Command.Timer(TimerAction.Start, 0).Bytes(),
            Command.Timer(TimerAction.Stop, 1).Bytes(), Command.Timer(TimerAction.Reset, 2).Bytes(),
        ];
        Assert.True(await Async.Eventually(() =>
            link.Writes.Where(write => expected.Contains(write, ByteArrays.Comparer)).SequenceEqual(expected, ByteArrays.Comparer)));
    }

    /// <summary>Starting the timer sends the start command only, with no reset before it.</summary>
    [Fact]
    public async Task StartTimerSendsOnlyTheStartCommand()
    {
        await using var scale = await ConnectedScale();
        await scale.StartTimerAsync();
        Assert.True(await Async.Eventually(() => link.Wrote(Command.Timer(TimerAction.Start, 0).Bytes())));
        var resets = Enumerable.Range(0, 256).Select(counter => Command.Timer(TimerAction.Reset, (byte)counter).Bytes());
        Assert.DoesNotContain(link.Writes, write => resets.Contains(write, ByteArrays.Comparer));
    }

    [Fact]
    public async Task EventIntervalsAreWrittenToTheScale()
    {
        await using var scale = await ConnectedScale();
        await scale.SetEventIntervalsAsync(TestScales.Intervals);
        Assert.True(await Async.Eventually(() => link.Wrote(TestScales.IntervalsFrame)));
    }

    /// <summary>The original Pearl gets a heartbeat before identify, and then repeatedly.</summary>
    [Fact]
    public async Task HeartbeatRepeatsOnTheOriginalPearl()
    {
        await using var scale = await ConnectedScale(TestScales.OriginalPearl);
        Assert.True(await Async.Eventually(() => link.Writes.FirstOrDefault() is { } first && first.SequenceEqual(Command.Heartbeat.Bytes())));
        Assert.True(await Async.Eventually(() => link.WriteCount(Command.Heartbeat.Bytes()) >= 3));
        Assert.True(scale.IsConnected);
    }

    /// <summary>Every other scale gets no heartbeat.</summary>
    [Fact]
    public async Task NoHeartbeatToOtherScales()
    {
        await using var scale = await ConnectedScale();
        await Task.Delay(TimeSpan.FromMilliseconds(5 * TestScales.Fast.HeartbeatInterval));
        Assert.Equal(0, link.WriteCount(Command.Heartbeat.Bytes()));
        Assert.True(scale.IsConnected);
    }

    [Fact]
    public async Task DisconnectEndsTheSession()
    {
        var scale = await ConnectedScale();
        var states = Async.Collect(scale.ConnectionStates());
        await scale.DisconnectAsync();
        await scale.DisconnectAsync();
        Assert.True(link.IsClosed);
        Assert.Equal([ConnectionState.Connected, ConnectionState.Disconnected(DisconnectReason.Requested)], await states);
        Assert.False(scale.IsConnected);
        Assert.Equal(AcaiaErrorKind.NotConnected, (await Assert.ThrowsAsync<AcaiaException>(() => scale.TareAsync())).Kind);
        Assert.Equal(AcaiaErrorKind.NotConnected, (await Assert.ThrowsAsync<AcaiaException>(() => scale.RequestStatusAsync())).Kind);
        Assert.Equal(ConnectionState.Disconnected(DisconnectReason.Requested), await Async.FirstAsync(scale.ConnectionStates()));
    }

    [Fact]
    public async Task ADroppedLinkIsReported()
    {
        await using var scale = await ConnectedScale();
        link.Drop();
        var state = await Async.FirstAsync(scale.ConnectionStates(), state => state != ConnectionState.Connected);
        Assert.Equal(ConnectionState.Disconnected(DisconnectReason.ConnectionLost), state);
        Assert.NotNull(await Async.FirstAsync(scale.WeightUpdates()));
    }

    [Fact]
    public async Task StartFailsWhenTheScaleStaysSilent()
    {
        var silent = new SessionTiming(HeartbeatInterval: 50, NotificationRequestDelay: 10, LivenessTimeout: 150);
        var scale = TestScales.Create(link, silent);
        var error = await Assert.ThrowsAsync<AcaiaException>(() => scale.StartAsync(CancellationToken.None));
        Assert.Equal(AcaiaErrorKind.ConnectionLost, error.Kind);
        Assert.True(link.IsClosed);
    }

    [Fact]
    public async Task AFailedWriteEndsTheConnection()
    {
        await using var scale = await ConnectedScale();
        link.FailWrites();
        // The next write fails: the notification request when it is still queued, or else the tare.
        // A failed notification request can end the connection before the tare is queued, so the
        // tare may fail with NotConnected.
        var tare = Record.ExceptionAsync(() => scale.TareAsync());
        var state = await Async.FirstAsync(scale.ConnectionStates(), state => state != ConnectionState.Connected);
        Assert.Equal(ConnectionState.Disconnected(DisconnectReason.ConnectionLost), state);
        Assert.True(await tare is null or AcaiaException { Kind: AcaiaErrorKind.NotConnected });
    }

    /// <summary>Cancelling the attempt ends it, and the attempt returns only once the link is closed.</summary>
    [Fact]
    public async Task CancellingStartEndsTheAttempt()
    {
        var scale = TestScales.Create(link);
        using var cancellation = new CancellationTokenSource();
        var attempt = scale.StartAsync(cancellation.Token);
        Assert.True(await Async.Eventually(() => link.Writes.Count >= 3));
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => attempt);
        Assert.True(link.IsClosed);
        Assert.False(scale.IsConnected);
    }

    [Fact]
    public async Task CommandsFailWhileConnecting()
    {
        var scale = TestScales.Create(link);
        using var cancellation = new CancellationTokenSource();
        var attempt = scale.StartAsync(cancellation.Token);
        Assert.True(await Async.Eventually(() => link.Writes.Count >= 1));
        Assert.Equal(AcaiaErrorKind.NotConnected, (await Assert.ThrowsAsync<AcaiaException>(() => scale.TareAsync())).Kind);
        Assert.Equal(AcaiaErrorKind.NotConnected, (await Assert.ThrowsAsync<AcaiaException>(() => scale.StartTimerAsync())).Kind);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => attempt);
    }

    [Fact]
    public async Task RawPacketsIncludeTheConnectionSequenceAndReceivedData()
    {
        var scale = await ConnectedScale();
        link.Push(SampleFrames.Status);
        var request = Command.NotificationRequest.Bytes();
        await Async.FirstAsync(scale.RawPackets(), p => p.Direction == PacketDirection.Sent && p.Bytes.Span.SequenceEqual(request));
        await Async.FirstAsync(scale.RawPackets(), p => p.Bytes.Span.SequenceEqual(SampleFrames.Status));
        await scale.DisconnectAsync();
        var packets = await Async.Collect(scale.RawPackets());
        var sent = packets.Where(p => p.Direction == PacketDirection.Sent).Select(p => p.Bytes.ToArray()).ToList();
        var received = packets.Where(p => p.Direction == PacketDirection.Received).Select(p => p.Bytes.ToArray()).ToList();
        Assert.Equal([Command.Identify.Bytes(), request], sent.Take(2));
        Assert.Equal([SampleFrames.Event, SampleFrames.Status], received);
        Assert.Equal(
            "EF DD 0B 30 31 32 33 34 35 36 37 38 39 30 31 32 33 34 9A 6D",
            packets.First(p => p.Direction == PacketDirection.Sent).HexString);
        Assert.Equal(packets.Select(p => p.Timestamp).Order(), packets.Select(p => p.Timestamp));
    }

    /// <summary>Disposing the scale disconnects it, closes the link, and ends the update sequences.</summary>
    [Fact]
    public async Task DisposingTheScaleClosesTheLink()
    {
        var scale = await ConnectedScale();
        var weights = Async.Collect(scale.WeightUpdates());
        await scale.DisposeAsync();
        Assert.True(link.IsClosed);
        Assert.Single(await weights);
    }

    [Fact]
    public async Task DisconnectWaitsForALinkThatIsAlreadyClosing()
    {
        var scale = await ConnectedScale();
        link.Drop();
        await scale.DisconnectAsync();
        Assert.True(link.IsClosed);
        Assert.False(scale.IsConnected);
    }

    [Fact]
    public async Task ACorruptedFrameIsSkipped()
    {
        await using var scale = await ConnectedScale();
        link.Push([.. SampleFrames.Status[..^1], 0xFF]);
        link.Push(SampleFrames.Status);
        Assert.Equal(100, await Async.FirstAsync(scale.BatteryUpdates()));
    }
}

/// <summary>Compares byte arrays by their contents.</summary>
internal sealed class ByteArrays : IEqualityComparer<byte[]>
{
    public static ByteArrays Comparer { get; } = new();

    public bool Equals(byte[]? x, byte[]? y) => x is null ? y is null : y is not null && x.AsSpan().SequenceEqual(y);

    public int GetHashCode(byte[] obj) => obj.Length;
}
