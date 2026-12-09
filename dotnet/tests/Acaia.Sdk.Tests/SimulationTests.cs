using Acaia.Sdk.Protocol;
using Acaia.Sdk.Session;
using Acaia.Sdk.Simulator;

namespace Acaia.Sdk.Tests;

/// <summary>
/// A session and a simulated scale wired together and driven by a virtual clock. Nothing here
/// waits: time is a number that the test moves forward.
/// </summary>
internal sealed class VirtualConnection
{
    /// <summary>The step of the virtual clock.</summary>
    private const long Step = 10;

    /// <summary>Starts the session at time 0.</summary>
    public VirtualConnection() => Deliver(Session.Start(0));

    /// <summary>The application side.</summary>
    public SessionCore Session { get; } = new(ScaleModel.Onyx);

    /// <summary>The scale side.</summary>
    public SimulatedScaleCore Scale { get; } = new();

    /// <summary>Every event the session reported, with the time it was reported at.</summary>
    public List<(long Time, SessionEvent Event)> Events { get; } = [];

    /// <summary>The current virtual time.</summary>
    public long Now { get; private set; }

    /// <summary>When <see langword="false"/>, notifications from the scale are dropped, as if the scale went out of range.</summary>
    public bool IsInRange { get; set; } = true;

    /// <summary>The events, without their times.</summary>
    public IEnumerable<SessionEvent> EventsOnly => Events.Select(entry => entry.Event);

    /// <summary>Moves the virtual clock forward, one step at a time.</summary>
    public void Run(long duration)
    {
        for (var step = 0; step < duration / Step; step++)
        {
            Now += Step;
            Deliver(Session.Advance(Now));
            var notifications = Scale.Advance(Now);
            if (!IsInRange)
            {
                continue;
            }
            foreach (var bytes in notifications)
            {
                Deliver(Session.Receive(bytes, Now));
            }
        }
    }

    /// <summary>Queues a command as the application would, and delivers it to the scale.</summary>
    public void Send(Command command) => Deliver([new SessionEffect.Send(command)]);

    /// <summary>Carries out the effects of the session.</summary>
    private void Deliver(IEnumerable<SessionEffect> effects)
    {
        foreach (var effect in effects)
        {
            switch (effect)
            {
                case SessionEffect.Send send: Scale.Receive(send.Command.Frame.Bytes, Now); break;
                case SessionEffect.Report report: Events.Add((Now, report.Event)); break;
            }
        }
    }
}

/// <summary>A session with a simulated scale, in virtual time.</summary>
public sealed class SimulationTests
{
    [Fact]
    public void TheConnectionSequenceCompletes()
    {
        var connection = new VirtualConnection();
        connection.Run(1_000);
        Assert.Equal([Command.Identify, Command.NotificationRequest], connection.Scale.ReceivedCommands);
        Assert.Equal(0, connection.Scale.UnrecognisedWriteCount);
        Assert.Equal(150, connection.Events.First(entry => entry.Event is SessionEvent.Ready).Time);
    }

    [Fact]
    public void AMinuteOfDataWithoutLoss()
    {
        var connection = new VirtualConnection();
        connection.Scale.SetLoad(365);
        connection.Run(60_000);
        var events = connection.EventsOnly.ToList();
        Assert.DoesNotContain(new SessionEvent.Lost(), events);
        Assert.Equal(600, events.OfType<SessionEvent.WeightReported>().Count());
        Assert.Equal(600, events.OfType<SessionEvent.TimerReported>().Count());
        Assert.Equal(60, events.Count(e => e == new SessionEvent.BatteryReported(87)));
        Assert.DoesNotContain(Command.Heartbeat, connection.Scale.ReceivedCommands);
        Assert.Equal(new WeightReading(365, 1, IsStable: true, IsNegative: false), events.OfType<SessionEvent.WeightReported>().Last().Reading);
    }

    [Fact]
    public void TareAndTimerCommandsTakeEffect()
    {
        var connection = new VirtualConnection();
        connection.Scale.SetLoad(500);
        connection.Run(500);
        connection.Send(Command.Tare);
        connection.Send(Command.Timer(TimerAction.Start));
        connection.Run(3_000);
        connection.Send(Command.Timer(TimerAction.Stop));
        connection.Run(1_000);
        var events = connection.EventsOnly.ToList();
        Assert.Equal(new WeightReading(0, 1, IsStable: true, IsNegative: false), events.OfType<SessionEvent.WeightReported>().Last().Reading);
        Assert.Equal(new TimerReading(0, 3, 0, TimerState.Stopped), events.OfType<SessionEvent.TimerReported>().Last().Reading);
    }

    [Fact]
    public void AStatusRequestIsAnswered()
    {
        var connection = new VirtualConnection();
        connection.Run(500);
        connection.Send(Command.StatusRequest);
        connection.Run(100);
        var status = new SessionEvent.StatusReported(new StatusReading(87, null));
        Assert.Equal([100L, 510L], connection.Events.Where(entry => entry.Event == status).Select(entry => entry.Time));
        Assert.Equal(Command.StatusRequest, connection.Scale.ReceivedCommands[^1]);
    }

    /// <summary>When the scale goes silent, the session reports the loss 5 seconds after the last frame.</summary>
    [Fact]
    public void SilenceIsDetectedAfterFiveSeconds()
    {
        var connection = new VirtualConnection();
        connection.Run(2_000);
        connection.IsInRange = false;
        connection.Run(10_000);
        Assert.Equal(7_000, connection.Events.First(entry => entry.Event is SessionEvent.Lost).Time);
        Assert.IsType<SessionEvent.Lost>(connection.Events[^1].Event);
    }
}
