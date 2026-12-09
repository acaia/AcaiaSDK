using Acaia.Sdk.Protocol;

namespace Acaia.Sdk.Simulator;

/// <summary>The behaviour of a simulated Onyx, without any input or output of its own.</summary>
/// <remarks>
/// The owner passes in the commands the application writes and the current time. The simulator
/// answers with the notifications a scale would send. It follows the Acaia Open Protocol: it starts
/// sending after the identify command, sends a weight and a timer item every 100 ms, sends its
/// battery level in a status message every second, and answers a status request with a status
/// message at once. The class is not thread-safe.
/// </remarks>
internal sealed class SimulatedScaleCore
{
    /// <summary>The time between two event messages, in milliseconds.</summary>
    public const long EventInterval = 100;

    /// <summary>The time between two status messages, in milliseconds.</summary>
    public const long StatusInterval = 1_000;

    /// <summary>The longest period for which missed event messages are sent late. Older ones are skipped.</summary>
    public const long MaxCatchUp = 1_000;

    /// <summary>The number of decimal places of the simulated weight, which is in grams.</summary>
    public const byte DecimalPlaces = 1;

    /// <summary>The battery level a simulated scale reports unless told otherwise.</summary>
    public const byte DefaultBatteryPercent = 87;

    /// <summary>The length of one timer step, and of one tenth of a second, in milliseconds.</summary>
    private const long Tenth = 100;

    /// <summary>The index in a frame of the counter of a timer command.</summary>
    private const int CounterIndex = Frame.PrefixLength;

    /// <summary>The index in a frame of the weight interval of a notification request.</summary>
    private const int WeightIntervalIndex = Frame.PrefixLength + 2;

    /// <summary>The index in a frame of the battery interval of a notification request.</summary>
    private const int BatteryIntervalIndex = Frame.PrefixLength + 4;

    /// <summary>The index in a frame of the timer interval of a notification request.</summary>
    private const int TimerIntervalIndex = Frame.PrefixLength + 6;

    /// <summary>Every command without parameters that the simulator recognises.</summary>
    private static readonly Command[] FixedCommands =
        [Command.Heartbeat, Command.Identify, Command.Tare, Command.StatusRequest];

    private readonly List<Command> receivedCommands = [];
    private long currentEventInterval = EventInterval;
    private int load;
    private int tareOffset;
    private int? previousNet;

    /// <summary>When the timer started counting, or <see langword="null"/> when it is not counting.</summary>
    private long? runningSince;

    /// <summary>The elapsed time the timer holds while it is not counting. Zero in the ready state.</summary>
    private long heldElapsed;

    /// <summary>Whether the timer is stopped. When it is neither running nor stopped, it is ready.</summary>
    private bool isStopped;

    private long? nextEvent;
    private long? nextStatus;

    /// <summary>Creates a simulated scale with an empty platform.</summary>
    /// <param name="batteryPercent">The battery level to report.</param>
    public SimulatedScaleCore(byte batteryPercent = DefaultBatteryPercent)
    {
        BatteryPercent = batteryPercent;
    }

    /// <summary>The battery level the simulator reports.</summary>
    public byte BatteryPercent { get; }

    /// <summary>The commands received so far, in order.</summary>
    public IReadOnlyList<Command> ReceivedCommands => receivedCommands;

    /// <summary>The number of writes that were not a known command frame.</summary>
    public int UnrecognisedWriteCount { get; private set; }

    /// <summary>Puts a load on the platform.</summary>
    /// <param name="tenthsOfGram">The total load, in tenths of a gram.</param>
    public void SetLoad(int tenthsOfGram) => load = tenthsOfGram;

    /// <summary>Processes one write from the application.</summary>
    /// <param name="bytes">The bytes of the write. A command is recognised only as one whole frame.</param>
    /// <param name="now">The current time.</param>
    public void Receive(ReadOnlySpan<byte> bytes, long now)
    {
        if (CommandFor(bytes) is not { } command)
        {
            UnrecognisedWriteCount++;
            return;
        }
        receivedCommands.Add(command);
        switch (command.Kind)
        {
            case CommandKind.EventIntervals:
                // Like Onyx, the simulated scale sends the timer with every weight, and the battery
                // level in the status message.
                SetEventInterval(command.WeightUnits, now);
                break;
            case CommandKind.Identify when nextEvent is null:
                nextEvent = now + currentEventInterval;
                nextStatus = now + EventInterval;
                break;
            case CommandKind.Tare:
                tareOffset = load;
                break;
            case CommandKind.Timer:
                ApplyTimer(command.Action, now);
                break;
            case CommandKind.StatusRequest when nextStatus is not null:
                // Before the identify command the scale stays silent.
                nextStatus = now;
                break;
        }
    }

    /// <summary>Produces the notifications that are due at <paramref name="now"/>.</summary>
    /// <param name="now">The current time.</param>
    /// <returns>The value of each notification, in order. Each one holds one frame.</returns>
    public IReadOnlyList<byte[]> Advance(long now)
    {
        if (nextEvent is not { } firstEvent || nextStatus is not { } firstStatus)
        {
            return [];
        }
        var notifications = new List<byte[]>();
        var last = firstEvent - currentEventInterval;
        for (var time = Math.Max(firstEvent, now - MaxCatchUp); time <= now; time += currentEventInterval)
        {
            notifications.Add(EventNotification(time));
            last = time;
        }
        nextEvent = last + currentEventInterval;
        if (firstStatus > now)
        {
            return notifications;
        }
        nextStatus = now + StatusInterval;
        notifications.Add(new Frame(MessageType.Status, StatusMessage.Payload(BatteryPercent)).Bytes);
        return notifications;
    }

    /// <summary>The command that a write holds, or <see langword="null"/> when the write is not one whole command frame.</summary>
    private static Command? CommandFor(ReadOnlySpan<byte> bytes)
    {
        foreach (var command in FixedCommands)
        {
            if (bytes.SequenceEqual(command.Frame.Bytes))
            {
                return command;
            }
        }
        // A timer command carries a counter, and a notification request its intervals.
        if (bytes.Length <= TimerIntervalIndex)
        {
            return bytes.Length > CounterIndex ? TimerCommandFor(bytes) : null;
        }
        var request = Command.IntervalsRequest(bytes[WeightIntervalIndex], bytes[BatteryIntervalIndex], bytes[TimerIntervalIndex]);
        return bytes.SequenceEqual(request.Frame.Bytes) ? request : null;
    }

    /// <summary>The timer command that a write holds, with any value of its counter.</summary>
    private static Command? TimerCommandFor(ReadOnlySpan<byte> bytes)
    {
        foreach (var action in Enum.GetValues<TimerAction>())
        {
            var command = Command.Timer(action, bytes[CounterIndex]);
            if (bytes.SequenceEqual(command.Frame.Bytes))
            {
                return command;
            }
        }
        return null;
    }

    /// <summary>
    /// Changes the time between two event messages. When the interval is a new one and the scale has
    /// started sending, the next message follows a whole interval later.
    /// </summary>
    private void SetEventInterval(byte tenths, long now)
    {
        var interval = Math.Max(tenths, (byte)1) * Tenth;
        if (interval == currentEventInterval)
        {
            return;
        }
        currentEventInterval = interval;
        nextEvent = nextEvent is null ? null : now + interval;
    }

    /// <summary>Applies a timer command. See section 5.5 of the protocol.</summary>
    private void ApplyTimer(TimerAction action, long now)
    {
        var isReady = runningSince is null && !isStopped;
        switch (action)
        {
            case TimerAction.Start when isReady:
                runningSince = now;
                break;
            case TimerAction.Stop when runningSince is { } since:
                heldElapsed = now - since;
                runningSince = null;
                isStopped = true;
                break;
            case TimerAction.Reset:
                runningSince = null;
                heldElapsed = 0;
                isStopped = false;
                break;
        }
    }

    /// <summary>Builds the event message for one point in time.</summary>
    private byte[] EventNotification(long time)
    {
        var net = load - tareOffset;
        var weight = new WeightReading(
            (uint)Math.Abs((long)net),
            DecimalPlaces,
            previousNet is null || previousNet == net,
            net < 0);
        previousNet = net;
        EventItem[] items = [new EventItem.WeightItem(weight), new EventItem.TimerItem(TimerReadingAt(time))];
        return new Frame(MessageType.Event, EventMessage.Payload(items)).Bytes;
    }

    /// <summary>The timer item for one point in time.</summary>
    private TimerReading TimerReadingAt(long time)
    {
        var (elapsed, state) = runningSince is { } since
            ? (Math.Max(time - since, 0), TimerState.Running)
            : (heldElapsed, isStopped ? TimerState.Stopped : TimerState.Ready);
        var steps = elapsed / Tenth;
        var seconds = steps / 10;
        return new TimerReading(
            (byte)Math.Min(seconds / 60, byte.MaxValue),
            (byte)(seconds % 60),
            (byte)(steps % 10),
            state);
    }
}

/// <summary>
/// The load the simulated scale carries over time: a repeating pour. The platform is empty, then the
/// load rises at a constant rate, then it holds. At the end of the cycle the load returns to zero, as
/// if the cup were removed.
/// </summary>
internal static class SimulatedPour
{
    /// <summary>The length of one cycle, in milliseconds.</summary>
    public const long Cycle = 20_000;

    /// <summary>The time in the cycle at which the load starts to rise.</summary>
    public const long PourStart = 2_000;

    /// <summary>The time in the cycle at which the load stops rising.</summary>
    public const long PourEnd = 12_000;

    /// <summary>The load at the end of the pour, in tenths of a gram.</summary>
    public const int FullLoad = 1_800;

    /// <summary>The load at a point in time.</summary>
    /// <param name="elapsed">The time since the simulation started, in milliseconds.</param>
    /// <returns>The load in tenths of a gram.</returns>
    public static int Load(long elapsed)
    {
        var position = Math.Max(elapsed, 0) % Cycle;
        if (position <= PourStart)
        {
            return 0;
        }
        if (position >= PourEnd)
        {
            return FullLoad;
        }
        return (int)(FullLoad * (position - PourStart) / (PourEnd - PourStart));
    }
}
