using Acaia.Sdk.Protocol;
using Acaia.Sdk.Session;
using Acaia.Sdk.Simulator;
using Acaia.Sdk.Transport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Acaia.Sdk.Tests;

public sealed class AcaiaCentralTests
{
    /// <summary>A central on a fake transport, in real time with short time constants.</summary>
    private static AcaiaCentral Central(FakeTransport transport) =>
        new(transport, TestScales.Fast, TimeProvider.System, NullLoggerFactory.Instance);

    /// <summary>Reads every scale a scan reports until the scan ends.</summary>
    private static async Task<List<DiscoveredScale>> Scales(AcaiaCentral central)
    {
        var found = new List<DiscoveredScale>();
        await foreach (var scale in central.ScanAsync())
        {
            found.Add(scale);
        }
        return found;
    }

    [Fact]
    public async Task ScanReportsOnlySupportedScales()
    {
        var onyx = new TransportDiscovery(1, "acaiam-o1234", -60);
        var other = new TransportDiscovery(2, "Headphones", -30);
        var found = await Scales(Central(new FakeTransport([other, onyx], new FakeLink())));
        Assert.Equal([onyx.Id], found.Select(scale => scale.Id));
        Assert.Equal("acaiam-o1234", found[0].Name);
        Assert.Equal(-60, found[0].Rssi);
    }

    [Fact]
    public async Task ScanReportsEverySupportedModel()
    {
        (string Name, ScaleModel Model)[] expected =
        [
            ("ACAIAM-O1234", ScaleModel.Onyx), ("PEARLS-1234", ScaleModel.PearlS), ("PEARL-1234", ScaleModel.Pearl),
            ("LUNAR-1234", ScaleModel.Lunar), ("PYXIS-1234", ScaleModel.Pyxis), ("CINCO-1234", ScaleModel.Cinco),
            ("ACAIAS-P1234", ScaleModel.Pyxis2), ("UMBRA-1234", ScaleModel.Umbra), ("COSMO-1234", ScaleModel.Cosmo),
            ("PROCHBT001", ScaleModel.PearlOrLunar), ("ACAIAS-1234", ScaleModel.Other),
        ];
        var discoveries = expected.Select((entry, index) => new TransportDiscovery((ulong)index + 1, entry.Name, null)).ToList();
        var found = await Scales(Central(new FakeTransport(discoveries, new FakeLink())));
        Assert.Equal(expected.Select(entry => entry.Name), found.Select(scale => scale.Name));
        Assert.Equal(expected.Select(entry => entry.Model), found.Select(scale => scale.Model));
    }

    [Fact]
    public async Task ScanPassesOnTheTransportsError()
    {
        var transport = new FakeTransport([], new FakeLink(), new AcaiaException(BluetoothIssue.PoweredOff));
        var error = await Assert.ThrowsAsync<AcaiaException>(() => Scales(Central(transport)));
        Assert.Equal(AcaiaErrorKind.BluetoothUnavailable, error.Kind);
        Assert.Equal(BluetoothIssue.PoweredOff, error.Issue);
    }

    /// <summary>A scan that the application stops reading, or cancels, ends the transport's scan.</summary>
    [Fact]
    public async Task AScanEndsWhenItsEnumerationEnds()
    {
        var onyx = new TransportDiscovery(7, "ACAIAM-O1234", null);
        var transport = new FakeTransport([onyx], new FakeLink(), staysOpen: true);
        var central = Central(transport);
        Assert.Equal(onyx.Id, (await Async.FirstAsync(central.ScanAsync())).Id);
        Assert.True(await Async.Eventually(() => transport.EndedScanCount == 1));

        using var cancellation = new CancellationTokenSource();
        var reader = Async.Collect(central.ScanAsync(cancellation.Token));
        Assert.True(await Async.Eventually(() => !reader.IsCompleted));
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader);
        Assert.True(await Async.Eventually(() => transport.EndedScanCount == 2));
    }

    [Fact]
    public void ADiscoveredScaleCanBeBuiltFromASupportedName()
    {
        var scale = DiscoveredScale.Create(42, "ACAIAM-O PREVIEW", -55);
        Assert.NotNull(scale);
        Assert.Equal(42UL, scale.Id);
        Assert.Equal(-55, scale.Rssi);
        Assert.Equal(ScaleModel.Onyx, scale.Model);
        Assert.Null(DiscoveredScale.Create(42, "Headphones"));
    }

    /// <summary>Connecting with intervals asks for them in the connection sequence, instead of the standard request.</summary>
    [Fact]
    public async Task ConnectingWithIntervalsAsksForThem()
    {
        var link = new FakeLink();
        link.Push(SampleFrames.Event);
        var onyx = new TransportDiscovery(3, "ACAIAM-O1234", null);
        var central = Central(new FakeTransport([onyx], link));
        var found = (await Scales(central)).Single();
        await using var scale = await central.ConnectAsync(found, TestScales.Intervals);
        Assert.True(await Async.Eventually(() => link.Wrote(TestScales.IntervalsFrame)));
        Assert.False(link.Wrote(Command.NotificationRequest.Bytes()));
    }

    [Fact]
    public async Task ConnectingToAnUnknownScaleFails()
    {
        var central = Central(new FakeTransport([], new FakeLink()));
        var unknown = new DiscoveredScale(9, "ACAIAM-O", null, ScaleModel.Onyx);
        var error = await Assert.ThrowsAsync<AcaiaException>(() => central.ConnectAsync(unknown));
        Assert.Equal(AcaiaErrorKind.ScaleNotFound, error.Kind);
    }

    [Fact]
    public async Task TheSimulatedCentralRefusesAnUnknownScale()
    {
        var central = AcaiaCentral.Simulated();
        var unknown = new DiscoveredScale(9, "ACAIAM-O", null, ScaleModel.Onyx);
        var error = await Assert.ThrowsAsync<AcaiaException>(() => central.ConnectAsync(unknown));
        Assert.Equal(AcaiaErrorKind.ScaleNotFound, error.Kind);
    }

    /// <summary>The simulated central works end to end: scan, connect, read, command, disconnect.</summary>
    [Fact]
    public async Task TheSimulatedScaleWorksEndToEnd()
    {
        var central = AcaiaCentral.Simulated();
        var discovered = await Async.FirstAsync(central.ScanAsync());
        Assert.Equal(SimulatedTransport.ScaleName, discovered.Name);
        Assert.Equal(SimulatedTransport.Rssi, discovered.Rssi);
        var scale = await central.ConnectAsync(discovered);
        Assert.Equal(WeightUnit.Grams, (await Async.FirstAsync(scale.WeightUpdates())).Unit);
        Assert.Equal(87, await Async.FirstAsync(scale.BatteryUpdates()));
        Assert.Equal(TimerState.Ready, (await Async.FirstAsync(scale.TimerUpdates())).State);
        await scale.StartTimerAsync();
        await Async.FirstAsync(scale.TimerUpdates(), timer => timer.State == TimerState.Running && timer.Elapsed > TimeSpan.Zero);
        await scale.RequestStatusAsync();
        Assert.Equal(new ScaleStatus(87, null), await Async.FirstAsync(scale.StatusUpdates()));
        await scale.DisconnectAsync();
        Assert.Equal(ConnectionState.Disconnected(DisconnectReason.Requested), await Async.FirstAsync(scale.ConnectionStates()));
    }

    /// <summary>The simulated scale runs in virtual time, so its timer follows the clock of the test.</summary>
    [Fact]
    public async Task TheSimulatedScaleRunsInVirtualTime()
    {
        var time = new FakeTimeProvider();
        var transport = new SimulatedTransport(time, NullLoggerFactory.Instance);
        var central = new AcaiaCentral(transport, SessionTiming.Standard, time, NullLoggerFactory.Instance);
        var connecting = central.ConnectAsync(DiscoveredScale.Create(transport.Discovery.Id, transport.Discovery.Name)!);
        await time.RunUntil(connecting);
        await using var scale = await connecting;
        await scale.StartTimerAsync();
        var started = time.GetUtcNow();
        long latestTicks = 0;
        using var stop = new CancellationTokenSource();
        var watcher = Task.Run(async () =>
        {
            await foreach (var timer in scale.TimerUpdates(stop.Token))
            {
                Interlocked.Exchange(ref latestTicks, timer.Elapsed.Ticks);
            }
        });
        await time.AdvanceUntil(() => Interlocked.Read(ref latestTicks) >= TimeSpan.FromSeconds(3).Ticks);
        var waited = time.GetUtcNow() - started;
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => watcher);
        Assert.True(scale.IsConnected);
        Assert.InRange(waited, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(4));
    }

    [Theory]
    [InlineData(AcaiaErrorKind.ScaleNotFound, "The scale was not found. Scan again.")]
    [InlineData(AcaiaErrorKind.ConnectionFailed, "The connection could not be established.")]
    [InlineData(AcaiaErrorKind.ConnectionTimedOut, "The scale did not respond in time.")]
    [InlineData(AcaiaErrorKind.ServiceNotFound, "The device is not a supported scale.")]
    [InlineData(AcaiaErrorKind.ConnectionLost, "The connection to the scale was lost.")]
    [InlineData(AcaiaErrorKind.NotConnected, "The scale is not connected.")]
    public void ErrorsHaveDescriptions(AcaiaErrorKind kind, string message)
    {
        var error = new AcaiaException(kind);
        Assert.Equal(kind, error.Kind);
        Assert.Null(error.Issue);
        Assert.Equal(message, error.Message);
    }

    [Theory]
    [InlineData(BluetoothIssue.PoweredOff, "Bluetooth is switched off.")]
    [InlineData(BluetoothIssue.Unauthorized, "This app is not allowed to use Bluetooth.")]
    [InlineData(BluetoothIssue.Unsupported, "This device does not support Bluetooth Low Energy.")]
    public void BluetoothErrorsHaveDescriptions(BluetoothIssue issue, string message)
    {
        var error = new AcaiaException(issue);
        Assert.Equal(AcaiaErrorKind.BluetoothUnavailable, error.Kind);
        Assert.Equal(issue, error.Issue);
        Assert.Equal(message, error.Message);
    }

    /// <summary>A Bluetooth error needs its issue, so the kind alone is refused.</summary>
    [Fact]
    public void BluetoothUnavailableNeedsAnIssue() =>
        Assert.Throws<ArgumentException>(() => new AcaiaException(AcaiaErrorKind.BluetoothUnavailable));
}
