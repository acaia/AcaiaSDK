using Acaia.Sdk.Protocol;
using Acaia.Sdk.Session;

namespace Acaia.Sdk.Tests;

/// <summary>Shorthands for the effects of a session.</summary>
internal static class Effects
{
    public static SessionEffect Send(Command command) => new SessionEffect.Send(command);

    public static SessionEffect Report(SessionEvent sessionEvent) => new SessionEffect.Report(sessionEvent);

    public static SessionEffect Ready { get; } = Report(new SessionEvent.Ready());

    public static SessionEffect Lost { get; } = Report(new SessionEvent.Lost());

    public static SessionEffect Weight(WeightReading reading) => Report(new SessionEvent.WeightReported(reading));

    public static SessionEffect Timer(TimerReading reading) => Report(new SessionEvent.TimerReported(reading));

    public static SessionEffect Battery(byte percent) => Report(new SessionEvent.BatteryReported(percent));

    public static SessionEffect Status(StatusReading reading) => Report(new SessionEvent.StatusReported(reading));
}

public sealed class SessionCoreTests
{
    /// <summary>A session that has started at time 0.</summary>
    private static SessionCore StartedSession()
    {
        var session = new SessionCore(ScaleModel.Onyx);
        session.Start(0);
        return session;
    }

    /// <summary>A session with a scale that gets the heartbeat, started at time 0.</summary>
    private static SessionCore HeartbeatSession(SessionTiming? timing = null)
    {
        var session = new SessionCore(ScaleModel.PearlOrLunar, sendsHeartbeat: true, timing: timing);
        session.Start(0);
        return session;
    }

    /// <summary>The connection sequence begins with the identify command.</summary>
    [Fact]
    public void StartSendsIdentify()
    {
        var session = new SessionCore(ScaleModel.Onyx);
        Assert.Equal([Effects.Send(Command.Identify)], session.Start(0));
        Assert.Empty(session.Start(10));
    }

    /// <summary>A scale that needs the heartbeat gets one before the identify command.</summary>
    [Fact]
    public void StartSendsAHeartbeatThenIdentifyToAScaleThatNeedsIt()
    {
        var session = new SessionCore(ScaleModel.PearlOrLunar, sendsHeartbeat: true);
        Assert.Equal([Effects.Send(Command.Heartbeat), Effects.Send(Command.Identify)], session.Start(0));
        Assert.Empty(session.Start(10));
    }

    [Fact]
    public void NotificationRequestIsSentAfter150Milliseconds()
    {
        var session = StartedSession();
        Assert.Equal(150, session.NextDeadline);
        Assert.Empty(session.Advance(149));
        Assert.Equal([Effects.Send(Command.NotificationRequest)], session.Advance(150));
        Assert.Empty(session.Advance(151));
    }

    /// <summary>
    /// A scale that is not ready when the first identify command arrives gets it again: while no
    /// message has arrived, identify and the notification request are repeated every second.
    /// </summary>
    [Fact]
    public void IdentifyIsRepeatedUntilTheScaleAnswers()
    {
        var session = StartedSession();
        Assert.Equal([Effects.Send(Command.NotificationRequest)], session.Advance(150));
        Assert.Empty(session.Advance(999));
        Assert.Equal([Effects.Send(Command.Identify)], session.Advance(1_000));
        Assert.Equal([Effects.Send(Command.NotificationRequest)], session.Advance(1_150));
        Assert.Equal([Effects.Send(Command.Identify)], session.Advance(2_000));
        Assert.Equal([Effects.Send(Command.NotificationRequest)], session.Advance(2_150));
        session.Receive(SampleFrames.Event, 2_500);
        Assert.Empty(session.Advance(3_000));
        Assert.Empty(session.Advance(4_000));
    }

    /// <summary>The identify retry and the heartbeat run side by side on a scale that needs both.</summary>
    [Fact]
    public void IdentifyIsRepeatedAlongsideTheHeartbeat()
    {
        var session = HeartbeatSession();
        Assert.Equal([Effects.Send(Command.NotificationRequest)], session.Advance(150));
        Assert.Equal([Effects.Send(Command.Identify)], session.Advance(1_000));
        Assert.Equal([Effects.Send(Command.Identify), Effects.Send(Command.Heartbeat)], session.Advance(2_000));
        session.Receive(SampleFrames.Event, 2_500);
        Assert.Equal([Effects.Send(Command.NotificationRequest), Effects.Ready], session.Advance(3_000));
        Assert.Equal([Effects.Send(Command.Heartbeat)], session.Advance(4_000));
    }

    [Fact]
    public void IdentifyIsSentOnceToAScaleThatAnswers()
    {
        var session = StartedSession();
        session.Advance(150);
        session.Receive(SampleFrames.Status, 300);
        Assert.Empty(session.Advance(1_000));
        Assert.Equal(5_300, session.NextDeadline);
    }

    /// <summary>An event message with one 3-byte timer item.</summary>
    private static byte[] TimerEvent(byte minutes, byte seconds, byte tenths) =>
        new Frame(MessageType.Event, [0x05, 0x07, minutes, seconds, tenths]).Bytes;

    /// <summary>A timer event of the session for a 3-byte timer item.</summary>
    private static SessionEffect Timer(byte minutes, byte seconds, byte tenths) =>
        Effects.Timer(new TimerReading(minutes, seconds, tenths, null));

    /// <summary>
    /// Seen on a Pearl: after every reset the scale sends <c>00 00 02</c>, whatever value the timer
    /// had. The reading is reported as zero until the timer value changes.
    /// </summary>
    [Fact]
    public void TenthsLeftOverAfterAResetAreReportedAsZero()
    {
        var session = new SessionCore(ScaleModel.Pearl);
        session.Start(0);
        Assert.Contains(Timer(0, 9, 2), session.Receive(TimerEvent(0, 9, 2), 100));
        session.TimerCommand(TimerAction.Reset);
        // The scale has not acted on the command yet.
        Assert.Equal([Timer(0, 9, 2)], session.Receive(TimerEvent(0, 9, 2), 200));
        Assert.Equal([Timer(0, 0, 0)], session.Receive(TimerEvent(0, 0, 2), 300));
        Assert.Equal([Timer(0, 0, 0)], session.Receive(TimerEvent(0, 0, 2), 400));
        session.TimerCommand(TimerAction.Start);
        Assert.Equal([Timer(0, 0, 0)], session.Receive(TimerEvent(0, 0, 2), 500));
        Assert.Equal([Timer(0, 0, 4)], session.Receive(TimerEvent(0, 0, 4), 600));
        Assert.Equal([Timer(0, 0, 2)], session.Receive(TimerEvent(0, 0, 2), 700));
    }

    [Fact]
    public void ATimerBelowOneSecondIsReportedAsItIsWithoutAReset()
    {
        var session = new SessionCore(ScaleModel.Pearl);
        session.Start(0);
        session.TimerCommand(TimerAction.Start);
        Assert.Contains(Timer(0, 0, 2), session.Receive(TimerEvent(0, 0, 2), 100));
        Assert.Equal([Timer(0, 0, 2)], session.Receive(TimerEvent(0, 0, 2), 200));
    }

    [Fact]
    public void TheConnectionSequenceAsksForTheGivenIntervals()
    {
        var intervals = new EventIntervals(TimeSpan.FromSeconds(0.1), TimeSpan.FromSeconds(0.2), TimeSpan.FromSeconds(20));
        var session = new SessionCore(ScaleModel.Onyx, intervals: intervals);
        session.Start(0);
        Assert.Equal([Effects.Send(Command.IntervalsRequest(1, 2, 2))], session.Advance(150));
    }

    [Fact]
    public void HeartbeatRepeatsEveryTwoSeconds()
    {
        var session = HeartbeatSession();
        session.Advance(150);
        var sent = new List<SessionEffect>();
        for (var time = 200; time <= 10_000; time += 100)
        {
            sent.AddRange(session.Receive(SampleFrames.Event, time));
            sent.AddRange(session.Advance(time));
        }
        Assert.Equal(5, sent.Count(effect => effect == Effects.Send(Command.Heartbeat)));
        Assert.DoesNotContain(Effects.Lost, sent);
    }

    /// <summary>A scale that needs no heartbeat never gets one, and stays connected while frames arrive.</summary>
    [Fact]
    public void NoHeartbeatIsSentToAScaleThatNeedsNone()
    {
        var session = StartedSession();
        session.Advance(150);
        var sent = new List<SessionEffect>();
        for (var time = 200; time <= 10_000; time += 100)
        {
            sent.AddRange(session.Receive(SampleFrames.Event, time));
            sent.AddRange(session.Advance(time));
        }
        Assert.DoesNotContain(Effects.Send(Command.Heartbeat), sent);
        Assert.DoesNotContain(Effects.Lost, sent);
        Assert.Equal(15_000, session.NextDeadline);
    }

    [Fact]
    public void ALateHeartbeatDoesNotCauseABurst()
    {
        var session = HeartbeatSession();
        session.Receive(SampleFrames.Event, 4_900);
        Assert.Equal(
            [Effects.Send(Command.NotificationRequest), Effects.Send(Command.Heartbeat), Effects.Ready],
            session.Advance(4_900));
        Assert.Empty(session.Advance(4_901));
        Assert.Equal(6_900, session.NextDeadline);
    }

    [Fact]
    public void ReadyNeedsTheNotificationRequestAndAFrame()
    {
        var session = StartedSession();
        session.Advance(150);
        Assert.Equal(
            [Effects.Ready, Effects.Weight(SampleFrames.Weight), Effects.Timer(SampleFrames.Timer)],
            session.Receive(SampleFrames.Event, 200));
        Assert.DoesNotContain(Effects.Ready, session.Receive(SampleFrames.Event, 300));
    }

    /// <summary>A frame that arrives before the notification request still counts. Onyx sends early.</summary>
    [Fact]
    public void AFrameBeforeTheNotificationRequestCountsTowardsReady()
    {
        var session = StartedSession();
        Assert.Equal(
            [Effects.Weight(SampleFrames.Weight), Effects.Timer(SampleFrames.Timer)],
            session.Receive(SampleFrames.Event, 50));
        Assert.Equal([Effects.Send(Command.NotificationRequest), Effects.Ready], session.Advance(150));
    }

    [Fact]
    public void TimerItemWithoutAStateByteFollowedByABatteryItem()
    {
        var session = new SessionCore(ScaleModel.PearlS);
        session.Start(0);
        var frame = new Frame(MessageType.Event, [0x07, 0x07, 0x01, 0x02, 0x03, 0x06, 0x50]).Bytes;
        Assert.Equal(
            [Effects.Timer(new TimerReading(1, 2, 3, null)), Effects.Battery(80)],
            session.Receive(frame, 10));
    }

    [Fact]
    public void AStatusMessageReportsTheBatteryLevelAndTheStatus()
    {
        var session = StartedSession();
        Assert.Equal(
            [Effects.Battery(100), Effects.Status(new StatusReading(100, null))],
            session.Receive(SampleFrames.Status, 10));
    }

    [Fact]
    public void AFrameCanArriveInParts()
    {
        var session = StartedSession();
        var split = SampleFrames.Event.Length / 2;
        Assert.Empty(session.Receive(SampleFrames.Event[..split], 10));
        Assert.Equal(2, session.Receive(SampleFrames.Event[split..], 20).Count);
    }

    [Fact]
    public void ARejectedFrameIsReportedAndDoesNotCountAsData()
    {
        var session = StartedSession();
        byte[] corrupted = [.. SampleFrames.Event[..^1], 0x00];
        Assert.Equal(
            [Effects.Report(new SessionEvent.FrameRejected(FrameFailure.ChecksumMismatch))],
            session.Receive(corrupted, 4_000));
        Assert.Equal([Effects.Lost], session.Advance(5_000));
    }

    [Fact]
    public void LostAfterFiveSecondsWithoutAFrame()
    {
        var session = StartedSession();
        session.Receive(SampleFrames.Event, 1_000);
        Assert.DoesNotContain(Effects.Lost, session.Advance(5_999));
        Assert.Equal([Effects.Lost], session.Advance(6_000));
        Assert.Null(session.NextDeadline);
        Assert.Empty(session.Advance(7_000));
        Assert.Empty(session.Receive(SampleFrames.Event, 7_000));
    }

    /// <summary>The next deadline is the earliest of the request, the next identify, the heartbeat, and the liveness check.</summary>
    [Fact]
    public void NextDeadlineIsTheEarliestPendingWork()
    {
        var session = new SessionCore(ScaleModel.PearlOrLunar, sendsHeartbeat: true);
        Assert.Null(session.NextDeadline);
        session.Start(1_000);
        Assert.Equal(1_150, session.NextDeadline);
        session.Advance(1_150);
        Assert.Equal(2_000, session.NextDeadline);
        session.Receive(SampleFrames.Event, 1_500);
        Assert.Equal(3_000, session.NextDeadline);
        session.Advance(3_000);
        Assert.Equal(5_000, session.NextDeadline);
        session.Advance(5_000);
        Assert.Equal(6_500, session.NextDeadline);
    }

    [Fact]
    public void AnIdleOrClosedSessionProducesNoEffects()
    {
        var idle = new SessionCore(ScaleModel.Onyx);
        Assert.Empty(idle.Receive(SampleFrames.Event, 0));
        Assert.Empty(idle.Advance(10_000));
        var closed = StartedSession();
        closed.Close();
        Assert.Empty(closed.Receive(SampleFrames.Event, 10));
        Assert.Empty(closed.Advance(150));
        Assert.Null(closed.NextDeadline);
    }

    [Fact]
    public void TimingCanBeReplaced()
    {
        var session = HeartbeatSession(new SessionTiming(HeartbeatInterval: 40, NotificationRequestDelay: 10, LivenessTimeout: 100));
        Assert.Equal([Effects.Send(Command.NotificationRequest)], session.Advance(10));
        Assert.Equal([Effects.Send(Command.Heartbeat)], session.Advance(40));
        Assert.Equal([Effects.Lost], session.Advance(100));
    }

    [Fact]
    public void TimerCommandsCarryACounter()
    {
        var session = StartedSession();
        Assert.Equal(Command.Timer(TimerAction.Start, 0), session.TimerCommand(TimerAction.Start));
        Assert.Equal(Command.Timer(TimerAction.Stop, 1), session.TimerCommand(TimerAction.Stop));
        Assert.Equal(Command.Timer(TimerAction.Reset, 2), session.TimerCommand(TimerAction.Reset));
        for (var counter = 3; counter < 255; counter++)
        {
            session.TimerCommand(TimerAction.Start);
        }
        Assert.Equal(Command.Timer(TimerAction.Start, 255), session.TimerCommand(TimerAction.Start));
        Assert.Equal(Command.Timer(TimerAction.Start, 0), session.TimerCommand(TimerAction.Start));
    }
}
