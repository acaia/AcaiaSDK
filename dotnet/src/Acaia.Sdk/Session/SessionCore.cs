using Acaia.Sdk.Protocol;

namespace Acaia.Sdk.Session;

/// <summary>
/// The protocol logic of one connection, without any input or output of its own.
/// </summary>
/// <remarks>
/// The owner tells the session what happened and when: the link opened, bytes arrived, time passed.
/// The session answers with effects: commands to send and events to report. Because time is a
/// parameter, tests run the whole connection sequence without waiting. The class is not thread-safe;
/// its owner uses it from one operation at a time.
/// </remarks>
internal sealed class SessionCore
{
    /// <summary>The stage of the session.</summary>
    private enum Phase
    {
        /// <summary>Created, and <see cref="Start"/> has not been called.</summary>
        Idle,

        /// <summary>The connection sequence is running or complete.</summary>
        Active,

        /// <summary>The session is over.</summary>
        Closed,
    }

    private readonly SessionTiming timing;
    private readonly Command notificationRequest;
    private readonly TimerItemLength timerLength;
    private readonly bool readsDecimalPlacesFromStatus;
    private readonly int? statusUnitIndex;
    private readonly bool sendsTimerMessages;

    /// <summary>The first payload byte of the next timer command. It wraps around after 255.</summary>
    private byte timerCounter;

    /// <summary>
    /// The timer state the last timer message gave, on a model that sends timer messages.
    /// <see langword="null"/> before the first one, and after a timer command from the application.
    /// </summary>
    private TimerState? timerState;

    /// <summary>The last timer reading reported.</summary>
    private TimerReading? lastTimer;

    /// <summary>The unit from the last status message. Grams until a status message arrives.</summary>
    private WeightUnit statusUnit = WeightUnit.Grams;

    private Phase phase = Phase.Idle;

    /// <summary>Finds frames in the received bytes.</summary>
    private FrameAssembler assembler = new();

    /// <summary>When to send the notification request, or <see langword="null"/> once it has been sent.</summary>
    private long? notificationRequestDeadline;

    /// <summary>Whether a reset command has been sent and the scale has not shown its result yet.</summary>
    private bool awaitsResetReading;

    /// <summary>
    /// The timer item a scale repeats after a reset. On some models its tenths are not zero.
    /// <see langword="null"/> when the timer has moved on since the reset.
    /// </summary>
    private TimerReading? resetResidue;

    /// <summary>When to send the identify command again, or <see langword="null"/> once the scale has answered.</summary>
    private long? identifyRetryDeadline;

    /// <summary>Whether the connected scale needs the heartbeat command.</summary>
    private readonly bool sendsHeartbeat;

    /// <summary>When to send the next heartbeat, or <see langword="null"/> when the scale needs none.</summary>
    private long? heartbeatDeadline;

    /// <summary>When the last valid frame arrived. Before the first frame, when the session started.</summary>
    private long lastFrameTime;

    /// <summary>Whether at least one valid frame has arrived.</summary>
    private bool hasSeenFrame;

    /// <summary>Whether <see cref="SessionEvent.Ready"/> has been reported.</summary>
    private bool isReady;

    /// <summary>Creates a session for one connection.</summary>
    /// <param name="model">The model of the connected scale.</param>
    /// <param name="sendsHeartbeat">
    /// Whether to send the heartbeat command. See section 5.1 of the Acaia Open Protocol.
    /// </param>
    /// <param name="timing">The time constants. Tests pass shorter ones.</param>
    /// <param name="intervals">How often the scale is asked to report.</param>
    public SessionCore(
        ScaleModel model,
        bool sendsHeartbeat = false,
        SessionTiming? timing = null,
        EventIntervals? intervals = null)
    {
        this.sendsHeartbeat = sendsHeartbeat;
        this.timing = timing ?? SessionTiming.Standard;
        notificationRequest = Command.FromIntervals(intervals ?? EventIntervals.Standard);
        timerLength = model.TimerItemLength();
        readsDecimalPlacesFromStatus = model.ReadsDecimalPlacesFromStatus();
        statusUnitIndex = model.StatusUnitIndex();
        sendsTimerMessages = model.SendsTimerMessages();
    }

    /// <summary>The next time <see cref="Advance"/> has work to do, or <see langword="null"/> when the session is not active.</summary>
    public long? NextDeadline
    {
        get
        {
            if (phase != Phase.Active)
            {
                return null;
            }
            var next = lastFrameTime + timing.LivenessTimeout;
            next = heartbeatDeadline is { } heartbeat ? Math.Min(next, heartbeat) : next;
            next = notificationRequestDeadline is { } request ? Math.Min(next, request) : next;
            return identifyRetryDeadline is { } retry ? Math.Min(next, retry) : next;
        }
    }

    /// <summary>Begins the connection sequence. Call once, when the link is open and notifications are on.</summary>
    /// <param name="now">The current time.</param>
    /// <returns>The identify command, after the first heartbeat when the scale needs one.</returns>
    public IReadOnlyList<SessionEffect> Start(long now)
    {
        if (phase != Phase.Idle)
        {
            return [];
        }
        phase = Phase.Active;
        lastFrameTime = now;
        if (!sendsHeartbeat)
        {
            return [new SessionEffect.Send(Identify(now))];
        }
        heartbeatDeadline = now + timing.HeartbeatInterval;
        return [new SessionEffect.Send(Command.Heartbeat), new SessionEffect.Send(Identify(now))];
    }

    /// <summary>Processes bytes from the scale.</summary>
    /// <param name="bytes">The value of one notification.</param>
    /// <param name="now">The current time.</param>
    /// <returns>The events decoded from the frames that are now complete.</returns>
    public IReadOnlyList<SessionEffect> Receive(ReadOnlySpan<byte> bytes, long now)
    {
        if (phase != Phase.Active)
        {
            return [];
        }
        var (next, outputs) = assembler.Feeding(bytes);
        assembler = next;
        var events = outputs.SelectMany(EventsFor).ToList();
        if (outputs.Any(output => output is FrameOutput.Found))
        {
            lastFrameTime = now;
            hasSeenFrame = true;
            // The scale has taken the identify command.
            identifyRetryDeadline = null;
        }
        return [.. ReadyEventIfDue().Concat(events).Select(Report)];
    }

    /// <summary>
    /// Does the work that is due at <paramref name="now"/>: the identify retry, the notification
    /// request, heartbeats when the scale needs them, and the liveness check.
    /// </summary>
    /// <param name="now">The current time.</param>
    /// <returns>The commands to send, or <see cref="SessionEvent.Lost"/> when the scale has gone silent.</returns>
    public IReadOnlyList<SessionEffect> Advance(long now)
    {
        if (phase != Phase.Active)
        {
            return [];
        }
        if (now - lastFrameTime >= timing.LivenessTimeout)
        {
            phase = Phase.Closed;
            return [Report(new SessionEvent.Lost())];
        }
        var commands = IdentifyRetryIfDue(now).Concat(NotificationRequestIfDue(now)).Concat(HeartbeatIfDue(now)).ToList();
        return [.. commands.Select(command => (SessionEffect)new SessionEffect.Send(command)), .. ReadyEventIfDue().Select(Report)];
    }

    /// <summary>
    /// Builds the next timer command. Each one carries the next value of the counter. A model that
    /// sends timer messages reports only the changes made on the scale itself, so its timer state is
    /// unknown from here until its next timer message.
    /// </summary>
    /// <param name="action">What the timer is to do.</param>
    /// <returns>The command to send.</returns>
    public Command TimerCommand(TimerAction action)
    {
        var command = Command.Timer(action, timerCounter);
        timerCounter = unchecked((byte)(timerCounter + 1));
        timerState = null;
        awaitsResetReading = awaitsResetReading || action == TimerAction.Reset;
        return command;
    }

    /// <summary>Ends the session. Later calls produce no effects.</summary>
    public void Close() => phase = Phase.Closed;

    private static SessionEffect Report(SessionEvent sessionEvent) => new SessionEffect.Report(sessionEvent);

    /// <summary>
    /// Sends the identify command again when the scale has not answered the last one. A scale that
    /// was not ready for the first one would otherwise stay silent.
    /// </summary>
    private IEnumerable<Command> IdentifyRetryIfDue(long now) =>
        identifyRetryDeadline is { } deadline && now >= deadline ? [Identify(now)] : [];

    /// <summary>Sends the identify command, and schedules the notification request and the next try.</summary>
    private Command Identify(long now)
    {
        notificationRequestDeadline = now + timing.NotificationRequestDelay;
        identifyRetryDeadline = now + timing.IdentifyRetryInterval;
        return Command.Identify;
    }

    /// <summary>Sends the notification request once its delay has passed.</summary>
    private IEnumerable<Command> NotificationRequestIfDue(long now)
    {
        if (notificationRequestDeadline is not { } deadline || now < deadline)
        {
            return [];
        }
        notificationRequestDeadline = null;
        return [notificationRequest];
    }

    /// <summary>Sends a heartbeat when one is due. A late heartbeat is not followed by a burst.</summary>
    private IEnumerable<Command> HeartbeatIfDue(long now)
    {
        if (heartbeatDeadline is not { } deadline || now < deadline)
        {
            return [];
        }
        heartbeatDeadline = now + timing.HeartbeatInterval;
        return [Command.Heartbeat];
    }

    /// <summary>Reports ready once: when the notification request has been sent and a frame has arrived.</summary>
    private IEnumerable<SessionEvent> ReadyEventIfDue()
    {
        if (isReady || notificationRequestDeadline is not null || !hasSeenFrame)
        {
            return [];
        }
        isReady = true;
        return [new SessionEvent.Ready()];
    }

    /// <summary>Decodes one output of the frame assembler, and keeps the unit of a status message.</summary>
    private IEnumerable<SessionEvent> EventsFor(FrameOutput output)
    {
        if (output is FrameOutput.Rejected rejected)
        {
            return [new SessionEvent.FrameRejected(rejected.Reason)];
        }
        var frame = ((FrameOutput.Found)output).Frame;
        switch (frame.Type)
        {
            case MessageType.Event:
                return EventMessage.Items(frame.Payload, timerLength).Select(EventFor).ToList();
            case MessageType.Timer:
                return TimerEvents(frame.Payload);
            case MessageType.Status:
                if (StatusMessage.Reading(frame.Payload, statusUnitIndex) is not { } reading)
                {
                    return [];
                }
                statusUnit = reading.Unit ?? statusUnit;
                return [new SessionEvent.BatteryReported(reading.BatteryPercent), new SessionEvent.StatusReported(reading)];
            default:
                return [];
        }
    }

    /// <summary>
    /// Converts one item of an event message. On the models that need it, the weight takes its
    /// decimal places from the unit of the last status message. A timer item without a state byte
    /// takes the state of the last timer message.
    /// </summary>
    private SessionEvent EventFor(EventItem item)
    {
        switch (item)
        {
            case EventItem.WeightItem { Reading: var weight }:
                return new SessionEvent.WeightReported(readsDecimalPlacesFromStatus ? weight.WithDecimalPlacesFor(statusUnit) : weight);
            case EventItem.TimerItem { Reading: var timer }:
                var reading = WithoutResetResidue(timer);
                var reported = sendsTimerMessages && reading.State is null ? reading.WithState(timerState) : reading;
                lastTimer = reported;
                return new SessionEvent.TimerReported(reported);
            default:
                return new SessionEvent.BatteryReported(((EventItem.BatteryItem)item).Percent);
        }
    }

    /// <summary>
    /// Reports the timer as zero after a reset, for as long as the scale repeats the same item with
    /// zero minutes and zero seconds. On some models the tenths of that item are not zero: Pearl
    /// sends <c>00 00 02</c> after every reset, which would read 0.2 seconds.
    /// </summary>
    private TimerReading WithoutResetResidue(TimerReading reading)
    {
        if (awaitsResetReading && reading.Minutes == 0 && reading.Seconds == 0)
        {
            awaitsResetReading = false;
            resetResidue = reading;
        }
        if (reading != resetResidue)
        {
            // The timer shows another value: the command has not taken effect yet, or the timer is
            // counting again.
            resetResidue = null;
            return reading;
        }
        return new TimerReading(0, 0, 0, reading.State);
    }

    /// <summary>
    /// Applies a timer message: the scale tells that its timer started, stopped, or was reset on the
    /// scale itself. See section 6.8 of the Acaia Open Protocol.
    /// </summary>
    /// <param name="payload">The payload of the message: a byte to ignore, then the action.</param>
    /// <returns>
    /// The last timer reading with its new state, or nothing when no reading has arrived yet, the
    /// model sends no timer messages, or the action is not known.
    /// </returns>
    private IEnumerable<SessionEvent> TimerEvents(ReadOnlySpan<byte> payload)
    {
        if (!sendsTimerMessages || payload.IsEmpty || !Enum.IsDefined((TimerAction)payload[^1]))
        {
            return [];
        }
        switch ((TimerAction)payload[^1])
        {
            case TimerAction.Start:
                timerState = TimerState.Running;
                break;
            case TimerAction.Reset:
                timerState = TimerState.Ready;
                lastTimer = TimerReading.Zero;
                break;
            default:
                timerState = TimerState.Stopped;
                break;
        }
        if (lastTimer is not { } timer)
        {
            return [];
        }
        lastTimer = timer.WithState(timerState);
        return [new SessionEvent.TimerReported(lastTimer.Value)];
    }
}
