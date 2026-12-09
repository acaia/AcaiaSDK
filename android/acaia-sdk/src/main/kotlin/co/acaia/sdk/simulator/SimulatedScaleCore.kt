package co.acaia.sdk.simulator

import co.acaia.sdk.protocol.Bytes
import co.acaia.sdk.protocol.Command
import co.acaia.sdk.protocol.EventItem
import co.acaia.sdk.protocol.EventMessage
import co.acaia.sdk.protocol.Frame
import co.acaia.sdk.protocol.MessageType
import co.acaia.sdk.protocol.StatusMessage
import co.acaia.sdk.protocol.TimerAction
import co.acaia.sdk.protocol.TimerReading
import co.acaia.sdk.protocol.TimerState
import co.acaia.sdk.protocol.WeightReading
import co.acaia.sdk.session.Milliseconds
import kotlin.math.abs

/**
 * The behaviour of a simulated Onyx, without any input or output of its own.
 *
 * The owner passes in the commands the application writes and the current time. The simulator
 * answers with the notifications a scale would send. It follows the Acaia Open Protocol: it starts
 * sending after the identify command, sends a weight and a timer item every 100 ms, sends its
 * battery level in a status message every second, and answers a status request with a status
 * message at once.
 *
 * The simulator is not thread-safe: its owner calls it from one thread at a time.
 *
 * @property batteryPercent The battery level the simulator reports.
 */
internal class SimulatedScaleCore(val batteryPercent: Int = DEFAULT_BATTERY_PERCENT) {
    /** The state of the simulated timer. */
    private sealed interface TimerPhase {
        /** At zero and not counting. */
        data object Ready : TimerPhase

        /** Counting since the given time. */
        data class Running(val since: Milliseconds) : TimerPhase

        /** Not counting, and holding the given elapsed time. */
        data class Stopped(val elapsed: Milliseconds) : TimerPhase
    }

    /** The commands received so far, in order. */
    var receivedCommands: List<Command> = emptyList()
        private set

    /** The number of writes that were not a known command frame. */
    var unrecognisedWriteCount: Int = 0
        private set

    /** The time between two event messages. The notification request sets it. */
    private var currentEventInterval = EVENT_INTERVAL

    /** The load on the platform, in tenths of a gram. */
    private var load = 0

    /** The load at the last tare, in tenths of a gram. */
    private var tareOffset = 0

    /** The weight in the previous event message, used to decide whether the weight is stable. */
    private var previousNet: Int? = null

    /** The state of the timer. */
    private var timer: TimerPhase = TimerPhase.Ready

    /** When to send the next event message, or `null` before the identify command. */
    private var nextEvent: Milliseconds? = null

    /** When to send the next status message, or `null` before the identify command. */
    private var nextStatus: Milliseconds? = null

    /**
     * Puts a load on the platform.
     *
     * @param tenthsOfGram The total load, in tenths of a gram.
     */
    fun setLoad(tenthsOfGram: Int) {
        load = tenthsOfGram
    }

    /**
     * Processes one write from the application.
     *
     * @param bytes The bytes of the write. A command is recognised only as one whole frame.
     * @param now The current time.
     */
    fun receive(bytes: Bytes, now: Milliseconds) {
        val command = command(bytes)
        if (command == null) {
            unrecognisedWriteCount += 1
            return
        }
        receivedCommands = receivedCommands + command
        when (command) {
            Command.Heartbeat -> Unit
            // Like Onyx, the simulated scale sends the timer with every weight, and the battery
            // level in the status message.
            is Command.Intervals -> setEventInterval(command.weight, now)
            Command.Identify -> if (nextEvent == null) {
                nextEvent = now + currentEventInterval
                nextStatus = now + EVENT_INTERVAL
            }
            Command.Tare -> tareOffset = load
            is Command.Timer -> timer = timer(timer, command.action, now)
            // Before the identify command the scale stays silent.
            Command.StatusRequest -> nextStatus = nextStatus?.let { now }
        }
    }

    /**
     * Produces the notifications that are due at [now].
     *
     * @param now The current time.
     * @return The value of each notification, in order. Each one holds one frame.
     */
    fun advance(now: Milliseconds): List<Bytes> {
        val firstEvent = nextEvent ?: return emptyList()
        val firstStatus = nextStatus ?: return emptyList()
        val start = maxOf(firstEvent, now - MAX_CATCH_UP)
        val eventTimes = if (start <= now) (start..now step currentEventInterval).toList() else emptyList()
        val events = eventTimes.map(::eventNotification)
        nextEvent = (eventTimes.lastOrNull() ?: (firstEvent - currentEventInterval)) + currentEventInterval
        if (firstStatus > now) {
            return events
        }
        nextStatus = now + STATUS_INTERVAL
        val status = Frame(MessageType.STATUS.raw, StatusMessage.payload(batteryPercent))
        return events + listOf(status.bytes)
    }

    /**
     * Changes the time between two event messages. When the interval is a new one and the scale
     * has started sending, the next message follows a whole interval later.
     */
    private fun setEventInterval(tenths: Int, now: Milliseconds) {
        val interval = maxOf(tenths, 1) * TENTH
        if (interval == currentEventInterval) {
            return
        }
        currentEventInterval = interval
        nextEvent = nextEvent?.let { now + interval }
    }

    /** Builds the event message for one point in time. */
    private fun eventNotification(time: Milliseconds): Bytes {
        val net = load - tareOffset
        val weight = WeightReading(
            rawValue = minOf(abs(net.toLong()), MAX_RAW_VALUE),
            decimalPlaces = DECIMAL_PLACES,
            isStable = previousNet?.let { it == net } ?: true,
            isNegative = net < 0,
        )
        previousNet = net
        val items = listOf(EventItem.Weight(weight), EventItem.Timer(timerReading(time)))
        return Frame(MessageType.EVENT.raw, EventMessage.payload(items)).bytes
    }

    /** The timer item for one point in time. */
    private fun timerReading(time: Milliseconds): TimerReading {
        val (elapsed, state) = when (val phase = timer) {
            TimerPhase.Ready -> 0L to TimerState.READY
            is TimerPhase.Running -> maxOf(time - phase.since, 0L) to TimerState.RUNNING
            is TimerPhase.Stopped -> phase.elapsed to TimerState.STOPPED
        }
        val steps = elapsed / TIMER_STEP
        val seconds = steps / STEPS_PER_SECOND
        return TimerReading(
            minutes = minOf(seconds / SECONDS_PER_MINUTE, MAX_MINUTES).toInt(),
            seconds = (seconds % SECONDS_PER_MINUTE).toInt(),
            tenths = (steps % STEPS_PER_SECOND).toInt(),
            state = state,
        )
    }

    internal companion object {
        /** The time between two event messages. */
        const val EVENT_INTERVAL: Milliseconds = 100

        /** The time between two status messages. */
        const val STATUS_INTERVAL: Milliseconds = 1_000

        /** The longest period for which missed event messages are sent late. Older ones are skipped. */
        const val MAX_CATCH_UP: Milliseconds = 1_000

        /** The number of decimal places of the simulated weight, which is in grams. */
        const val DECIMAL_PLACES: Int = 1

        /** The battery level a simulated scale reports unless told otherwise. */
        const val DEFAULT_BATTERY_PERCENT: Int = 87

        /** The length of one timer step, a tenth of a second. */
        private const val TIMER_STEP: Milliseconds = 100

        /** The number of timer steps in one second. */
        private const val STEPS_PER_SECOND = 10L

        /** The number of seconds in one minute. */
        private const val SECONDS_PER_MINUTE = 60L

        /** The largest value of the minutes byte. */
        private const val MAX_MINUTES = 255L

        /** The largest unsigned 32-bit value of a weight item. */
        private const val MAX_RAW_VALUE = 0xFFFF_FFFFL

        /** The length of one tenth of a second. */
        private const val TENTH: Milliseconds = 100

        /** Every command without parameters that the simulator recognises. */
        private val COMMANDS = listOf(Command.Heartbeat, Command.Identify, Command.Tare, Command.StatusRequest)

        /** The index in a frame of the counter of a timer command. */
        private val COUNTER_INDEX = Frame.PREFIX_LENGTH

        /** The index in a frame of the weight interval of a notification request. */
        private val WEIGHT_INTERVAL_INDEX = Frame.PREFIX_LENGTH + 2

        /** The index in a frame of the battery interval of a notification request. */
        private val BATTERY_INTERVAL_INDEX = Frame.PREFIX_LENGTH + 4

        /** The index in a frame of the timer interval of a notification request. */
        private val TIMER_INTERVAL_INDEX = Frame.PREFIX_LENGTH + 6

        /** The command that a write holds, or `null` when the write is not one whole command frame. */
        private fun command(bytes: Bytes): Command? {
            COMMANDS.firstOrNull { it.frame.bytes == bytes }?.let { return it }
            // A timer command carries a counter, and a notification request its intervals.
            if (bytes.size <= TIMER_INTERVAL_INDEX) {
                return if (bytes.size > COUNTER_INDEX) timerCommand(bytes) else null
            }
            val request = Command.Intervals(
                weight = bytes[WEIGHT_INTERVAL_INDEX],
                battery = bytes[BATTERY_INTERVAL_INDEX],
                timer = bytes[TIMER_INTERVAL_INDEX],
            )
            return if (request.frame.bytes == bytes) request else null
        }

        /** The timer command that a write holds, with any value of its counter. */
        private fun timerCommand(bytes: Bytes): Command? = TimerAction.entries
            .map { Command.Timer(it, bytes[COUNTER_INDEX]) }
            .firstOrNull { it.frame.bytes == bytes }

        /** The timer state after a timer command. See section 5.5 of the protocol. */
        private fun timer(phase: TimerPhase, action: TimerAction, now: Milliseconds): TimerPhase = when {
            action == TimerAction.START && phase == TimerPhase.Ready -> TimerPhase.Running(now)
            action == TimerAction.STOP && phase is TimerPhase.Running -> TimerPhase.Stopped(now - phase.since)
            action == TimerAction.RESET -> TimerPhase.Ready
            else -> phase
        }
    }
}
