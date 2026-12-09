using System.Threading.Channels;
using Acaia.Sdk.Protocol;
using Acaia.Sdk.Transport;
using Microsoft.Extensions.Logging.Abstractions;

namespace Acaia.Sdk.Tests;

/// <summary>The timer commands: the spacing the protocol asks for, and scales without a timer.</summary>
public sealed class AcaiaScaleTimerTests
{
    /// <summary>The message type of the timer command.</summary>
    private const byte TimerType = 0x0D;

    private readonly TimedLink link = new();

    /// <summary>Connects a scale of the given model on the timed link.</summary>
    private async Task<AcaiaScale> ConnectedScale(string name, ScaleModel model)
    {
        var discovered = new DiscoveredScale(0x1234, name, null, model);
        var scale = new AcaiaScale(discovered, link, TestScales.Fast, TimeProvider.System, EventIntervals.Standard, NullLoggerFactory.Instance);
        link.Push(SampleFrames.Event);
        await scale.StartAsync(CancellationToken.None);
        return scale;
    }

    [Fact]
    public async Task TimerCommandsAreWrittenAtLeast250MillisecondsApart()
    {
        await using var scale = await ConnectedScale("ACAIAM-O TEST", ScaleModel.Onyx);
        await scale.StopTimerAsync();
        await scale.ResetTimerAsync();
        await scale.StartTimerAsync();
        await scale.TareAsync();
        Assert.True(await Async.Eventually(() => link.TimerTimes().Count == 3 && link.Wrote(Command.Tare.Bytes())));
        var times = link.TimerTimes();
        foreach (var (earlier, later) in times.Zip(times.Skip(1)))
        {
            // The link notes a write when it arrives, and the SDK counts from the end of that write, so the bound is exact.
            Assert.InRange(later - earlier, TimeSpan.FromMilliseconds(AcaiaScale.TimerCommandSpacing), TimeSpan.MaxValue);
        }
    }

    [Fact]
    public async Task AScaleWithoutATimerReceivesNoTimerCommand()
    {
        await using var scale = await ConnectedScale("UMBRA TEST", ScaleModel.Umbra);
        Assert.False(scale.HasTimer);
        await scale.StartTimerAsync();
        await scale.StopTimerAsync();
        await scale.ResetTimerAsync();
        await scale.TareAsync();
        Assert.True(await Async.Eventually(() => link.Wrote(Command.Tare.Bytes())));
        Assert.Empty(link.TimerTimes());
    }

    [Fact]
    public void OnlyUmbraAndAScaleTreatedAsUmbraHaveNoTimer()
    {
        foreach (var model in ScaleModels.All)
        {
            Assert.Equal(model != ScaleModel.Umbra && model != ScaleModel.Other, model.HasTimer());
        }
        Assert.False(new DiscoveredScale(1, "UMBRA", null, ScaleModel.Umbra).HasTimer);
        // The name ACAIAS does not give the model, so the scale is treated as Umbra. ACAIAS-P is Pyxis2.
        Assert.False(DiscoveredScale.Create(3, "ACAIAS-1A2B")!.HasTimer);
        Assert.True(DiscoveredScale.Create(4, "ACAIAS-P1A2B")!.HasTimer);
        Assert.True(new DiscoveredScale(2, "PEARLS", null, ScaleModel.PearlS).HasTimer);
    }

    /// <summary>A link that records each write with the time it arrived.</summary>
    private sealed class TimedLink : IScaleLink
    {
        private readonly Channel<byte[]> channel = Channel.CreateUnbounded<byte[]>();
        private readonly Lock gate = new();
        private readonly List<(byte[] Bytes, TimeSpan Time)> writes = [];
        private readonly long origin = TimeProvider.System.GetTimestamp();

        /// <inheritdoc/>
        public ChannelReader<byte[]> Incoming => channel.Reader;

        /// <summary>Delivers bytes as one notification from the scale.</summary>
        public void Push(byte[] bytes) => channel.Writer.TryWrite(bytes);

        /// <summary>The times at which the timer commands arrived.</summary>
        public IReadOnlyList<TimeSpan> TimerTimes()
        {
            lock (gate)
            {
                return [.. writes.Where(write => write.Bytes[2] == TimerType).Select(write => write.Time)];
            }
        }

        /// <summary>Whether a write with these bytes arrived.</summary>
        public bool Wrote(byte[] bytes)
        {
            lock (gate)
            {
                return writes.Any(write => write.Bytes.SequenceEqual(bytes));
            }
        }

        /// <inheritdoc/>
        public Task WriteAsync(byte[] bytes, CancellationToken cancellationToken)
        {
            var time = TimeProvider.System.GetElapsedTime(origin);
            lock (gate)
            {
                writes.Add((bytes, time));
            }
            return Task.CompletedTask;
        }

        /// <inheritdoc/>
        public Task CloseAsync()
        {
            channel.Writer.TryComplete();
            return Task.CompletedTask;
        }
    }
}
