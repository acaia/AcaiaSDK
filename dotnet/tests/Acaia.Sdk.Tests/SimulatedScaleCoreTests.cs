using Acaia.Sdk.Protocol;
using Acaia.Sdk.Simulator;

namespace Acaia.Sdk.Tests;

/// <summary>Decodes what a simulated scale sends, the way an application would.</summary>
internal sealed class SimulatedScaleObserver
{
    private FrameAssembler assembler = new();

    public List<WeightReading> Weights { get; } = [];

    public List<TimerReading> Timers { get; } = [];

    public List<byte> Batteries { get; } = [];

    /// <summary>Decodes the notifications of one step.</summary>
    public void Observe(IEnumerable<byte[]> notifications)
    {
        foreach (var bytes in notifications)
        {
            var (next, outputs) = assembler.Feeding(bytes);
            assembler = next;
            foreach (var found in outputs.OfType<FrameOutput.Found>())
            {
                Record(found.Frame);
            }
        }
    }

    private void Record(Frame frame)
    {
        if (frame.Type == MessageType.Status)
        {
            if (StatusMessage.BatteryPercent(frame.Payload) is { } percent)
            {
                Batteries.Add(percent);
            }
            return;
        }
        foreach (var item in EventMessage.Items(frame.Payload, TimerItemLength.WithState))
        {
            switch (item)
            {
                case EventItem.WeightItem weight: Weights.Add(weight.Reading); break;
                case EventItem.TimerItem timer: Timers.Add(timer.Reading); break;
                case EventItem.BatteryItem battery: Batteries.Add(battery.Percent); break;
            }
        }
    }
}

public sealed class SimulatedScaleCoreTests
{
    /// <summary>A simulated scale that received the identify command at time 0.</summary>
    private static SimulatedScaleCore IdentifiedScale()
    {
        var scale = new SimulatedScaleCore();
        scale.Receive(Command.Identify.Frame.Bytes, 0);
        return scale;
    }

    /// <summary>Runs a scale from one time to another in steps of 10 ms and decodes what it sends.</summary>
    private static SimulatedScaleObserver Run(SimulatedScaleCore scale, long start, long end)
    {
        var observer = new SimulatedScaleObserver();
        for (var time = start; time <= end; time += 10)
        {
            observer.Observe(scale.Advance(time));
        }
        return observer;
    }

    private static void Send(SimulatedScaleCore scale, Command command, long now) => scale.Receive(command.Frame.Bytes, now);

    [Fact]
    public void SilentBeforeIdentify()
    {
        var scale = new SimulatedScaleCore();
        Send(scale, Command.Heartbeat, 0);
        Assert.Empty(scale.Advance(5_000));
        Assert.Equal([Command.Heartbeat], scale.ReceivedCommands);
    }

    [Fact]
    public void SendsEventsEvery100MillisecondsAndStatusEverySecond()
    {
        var observed = Run(IdentifiedScale(), 0, 3_000);
        Assert.Equal(30, observed.Weights.Count);
        Assert.Equal(30, observed.Timers.Count);
        Assert.Equal([87, 87, 87], observed.Batteries);
    }

    /// <summary>A status request is answered with a status message at once, not at the next full second.</summary>
    [Fact]
    public void AStatusRequestIsAnsweredAtOnce()
    {
        var scale = IdentifiedScale();
        Assert.Equal([87], Run(scale, 0, 150).Batteries);
        Send(scale, Command.StatusRequest, 400);
        Assert.Equal([87], Run(scale, 400, 400).Batteries);
        Assert.Equal(0, scale.UnrecognisedWriteCount);
    }

    /// <summary>The weight follows the load, and is marked as changing only while it changes.</summary>
    [Fact]
    public void WeightFollowsTheLoad()
    {
        var scale = IdentifiedScale();
        scale.SetLoad(263);
        var observed = Run(scale, 0, 300);
        Assert.Equal([26.3m, 26.3m, 26.3m], observed.Weights.Select(w => w.Value));
        Assert.All(observed.Weights, w => Assert.True(w.IsStable));
        scale.SetLoad(300);
        var changed = Run(scale, 310, 500);
        Assert.Equal([false, true], changed.Weights.Select(w => w.IsStable));
        Assert.All(changed.Weights, w => Assert.Equal(WeightUnit.Grams, w.Unit));
    }

    /// <summary>Tare sets the current load as zero. A lighter load then reads negative.</summary>
    [Fact]
    public void TareZeroesTheWeight()
    {
        var scale = IdentifiedScale();
        scale.SetLoad(1_500);
        Send(scale, Command.Tare, 10);
        Assert.Equal([0m], Run(scale, 10, 100).Weights.Select(w => w.Value));
        scale.SetLoad(1_000);
        var lighter = Run(scale, 110, 200).Weights;
        Assert.Equal([-50m], lighter.Select(w => w.Value));
        Assert.Equal([true], lighter.Select(w => w.IsNegative));
    }

    /// <summary>The timer follows section 5.5 of the protocol for Onyx.</summary>
    [Fact]
    public void TimerFollowsTheOnyxRules()
    {
        var scale = IdentifiedScale();
        Assert.Equal(new TimerReading(0, 0, 0, TimerState.Ready), Run(scale, 0, 100).Timers[^1]);

        Send(scale, Command.Timer(TimerAction.Start), 100);
        Send(scale, Command.Timer(TimerAction.Start), 1_000); // No effect while running.
        Assert.Equal(new TimerReading(0, 2, 5, TimerState.Running), Run(scale, 110, 2_600).Timers[^1]);

        Send(scale, Command.Timer(TimerAction.Stop), 2_700);
        Send(scale, Command.Timer(TimerAction.Start), 3_000); // Ignored while stopped.
        Assert.Equal(new TimerReading(0, 2, 6, TimerState.Stopped), Run(scale, 2_710, 5_000).Timers[^1]);

        Send(scale, Command.Timer(TimerAction.Reset), 5_000);
        Assert.Equal(new TimerReading(0, 0, 0, TimerState.Ready), Run(scale, 5_010, 5_100).Timers[^1]);
    }

    [Fact]
    public void TimerReportsMinutes()
    {
        var scale = IdentifiedScale();
        Send(scale, Command.Timer(TimerAction.Start), 0);
        Assert.Equal(new TimerReading(2, 5, 4, TimerState.Running), Run(scale, 125_000, 125_400).Timers[^1]);
    }

    [Fact]
    public void UnrecognisedWritesAreCounted()
    {
        var scale = new SimulatedScaleCore();
        scale.Receive([0xEF, 0xDD, 0x0A, 0x00], 0);
        scale.Receive(Command.Tare.Frame.Bytes[..^1], 0);
        Assert.Equal(2, scale.UnrecognisedWriteCount);
        Assert.Empty(scale.ReceivedCommands);
        Assert.Empty(scale.Advance(1_000));
    }

    /// <summary>After a long gap the scale sends at most one second of missed events.</summary>
    [Fact]
    public void MissedEventsAreBounded()
    {
        var scale = IdentifiedScale();
        Assert.Equal(12, scale.Advance(60_000).Count);
        Assert.Empty(scale.Advance(60_050));
        Assert.Single(scale.Advance(60_100));
    }

    /// <summary>The simulated pour is empty, then rises, then holds, and repeats.</summary>
    [Theory]
    [InlineData(-5, 0)]
    [InlineData(0, 0)]
    [InlineData(2_000, 0)]
    [InlineData(7_000, 900)]
    [InlineData(12_000, 1_800)]
    [InlineData(19_999, 1_800)]
    [InlineData(20_000, 0)]
    [InlineData(27_000, 900)]
    public void TheSimulatedPourRisesAndHolds(long elapsed, int expected) =>
        Assert.Equal(expected, SimulatedPour.Load(elapsed));

    [Fact]
    public void TheWeightIntervalChangesTheEventRate()
    {
        var scale = new SimulatedScaleCore();
        Send(scale, Command.Identify, 0);
        Send(scale, Command.IntervalsRequest(5, 2, 2), 0);
        var counts = new[] { 500L, 1_000, 1_500, 2_000 }
            .Select(time => scale.Advance(time).Count(bytes => bytes[Frame.HeaderLength] == MessageType.Event));
        Assert.Equal([1, 1, 1, 1], counts);
        Assert.Equal(0, scale.UnrecognisedWriteCount);
        Assert.Equal(Command.IntervalsRequest(5, 2, 2), scale.ReceivedCommands[^1]);
    }

    [Fact]
    public void ATimerCommandWithACounterIsRecognised()
    {
        var scale = new SimulatedScaleCore();
        Send(scale, Command.Timer(TimerAction.Start, 7), 0);
        Assert.Equal(0, scale.UnrecognisedWriteCount);
        Assert.Equal([Command.Timer(TimerAction.Start, 7)], scale.ReceivedCommands);
    }
}
