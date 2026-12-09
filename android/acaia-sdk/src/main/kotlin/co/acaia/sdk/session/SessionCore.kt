package co.acaia.sdk.session

import co.acaia.sdk.EventIntervals
import co.acaia.sdk.WeightUnit
import co.acaia.sdk.protocol.Bytes
import co.acaia.sdk.protocol.Command
import co.acaia.sdk.protocol.EventItem
import co.acaia.sdk.protocol.EventMessage
import co.acaia.sdk.protocol.FrameAssembler
import co.acaia.sdk.protocol.MessageType
import co.acaia.sdk.protocol.ScaleModel
import co.acaia.sdk.protocol.StatusMessage
import co.acaia.sdk.protocol.StatusReading
import co.acaia.sdk.protocol.TimerAction
import co.acaia.sdk.protocol.TimerReading
import co.acaia.sdk.protocol.TimerState
import co.acaia.sdk.protocol.WeightReading

/** Something a session reports to its owner. */
internal sealed interface SessionEvent {
    /** The connection sequence is complete and the scale is sending data. */
    data object Ready : SessionEvent

    /** The scale reported a weight. */
    data class Weight(val reading: WeightReading) : SessionEvent

    /** The scale reported its timer. */
    data class Timer(val reading: TimerReading) : SessionEvent

    /** The scale reported its battery level. */
    data class Battery(val percent: Int) : SessionEvent

    /** The scale sent a status message. */
    data class Status(val reading: StatusReading) : SessionEvent

    /** A frame was received and rejected. */
    data class FrameRejected(val failure: FrameAssembler.Failure) : SessionEvent

    /** No valid frame arrived within the liveness timeout. The session is over. */
    data object Lost : SessionEvent
}

/**
 * The protocol logic of one connection, without any input or output of its own.
 *
 * The owner tells the session what happened and when: the link opened, bytes arrived, time
 * passed. The session answers with effects: commands to send and events to report. Because time
 * is a parameter, tests run the whole connection sequence without waiting.
 *
 * The session is not thread-safe: its owner calls it from one thread at a time.
 *
 * @param model The model of the connected scale.
 * @param sendsHeartbeat Whether to send the heartbeat command. See section 5.1 of the Acaia Open
 *   Protocol.
 * @param timing The time constants. Tests pass shorter ones.
 * @param intervals How often the scale is asked to report.
 */
internal class SessionCore(
    model: ScaleModel,
    private val sendsHeartbeat: Boolean = false,
    private val timing: SessionTiming = SessionTiming.STANDARD,
    intervals: EventIntervals = EventIntervals.STANDARD,
) {
    /** Something the owner must do. */
    sealed interface Effect {
        /** Write this command to the scale. */
        data class Send(val command: Command) : Effect

        /** Report this event. */
        data class Report(val event: SessionEvent) : Effect
    }

    /** The stage of the session. */
    private enum class Phase {
        /** Created, and [start] has not been called. */
        IDLE,

        /** The connection sequence is running or complete. */
        ACTIVE,

        /** The session is over. */
        CLOSED,
    }

    /** The notification request of the connection sequence. */
    private val notificationRequest: Command = Command.eventIntervals(intervals)

    /** The length of the timer item the connected model sends. */
    private val timerLength = model.timerItemLength

    /** Whether the decimal places of a weight come from the unit in the status message. */
    private val readsDecimalPlacesFromStatus = model.readsDecimalPlacesFromStatus

    /** The index of the unit byte in the status message of the connected model, or `null`. */
    private val statusUnitIndex = model.statusUnitIndex

    /** Whether the connected model sends timer messages. */
    private val sendsTimerMessages = model.sendsTimerMessages

    /** The first payload byte of the next timer command. It wraps around after 255. */
    private var timerCounter = 0

    /**
     * The timer state the last timer message gave, on a model that sends timer messages. `null`
     * before the first one, and after a timer command from the application.
     */
    private var timerState: TimerState? = null

    /** The last timer reading reported. */
    private var lastTimer: TimerReading? = null

    /** The unit from the last status message. Grams until a status message arrives. */
    private var statusUnit = WeightUnit.GRAMS

    /** The stage of the session. */
    private var phase = Phase.IDLE

    /** Finds frames in the received bytes. */
    private var assembler = FrameAssembler()

    /** When to send the notification request, or `null` once it has been sent. */
    private var notificationRequestDeadline: Milliseconds? = null

    /** Whether a reset command has been sent and the scale has not shown its result yet. */
    private var awaitsResetReading = false

    /**
     * The timer item a scale repeats after a reset. On some models its tenths are not zero.
     * `null` when the timer has moved on since the reset.
     */
    private var resetResidue: TimerReading? = null

    /** When to send the identify command again, or `null` once the scale has answered. */
    private var identifyRetryDeadline: Milliseconds? = null

    /** When to send the next heartbeat, or `null` when the scale needs none. */
    private var heartbeatDeadline: Milliseconds? = null

    /** When the last valid frame arrived. Before the first frame, when the session started. */
    private var lastFrameTime: Milliseconds = 0

    /** Whether at least one valid frame has arrived. */
    private var hasSeenFrame = false

    /** Whether `Ready` has been reported. */
    private var isReady = false

    /** The next time [advance] has work to do, or `null` when the session is not active. */
    val nextDeadline: Milliseconds?
        get() {
            if (phase != Phase.ACTIVE) {
                return null
            }
            val liveness = lastFrameTime + timing.livenessTimeout
            return listOfNotNull(notificationRequestDeadline, identifyRetryDeadline, heartbeatDeadline, liveness).min()
        }

    /**
     * Begins the connection sequence. Call once, when the link is open and notifications are on.
     *
     * @param now The current time.
     * @return The identify command, after the first heartbeat when the scale needs one.
     */
    fun start(now: Milliseconds): List<Effect> {
        if (phase != Phase.IDLE) {
            return emptyList()
        }
        phase = Phase.ACTIVE
        lastFrameTime = now
        if (!sendsHeartbeat) {
            return identify(now).map(Effect::Send)
        }
        heartbeatDeadline = now + timing.heartbeatInterval
        return (listOf(Command.Heartbeat) + identify(now)).map(Effect::Send)
    }

    /**
     * Processes bytes from the scale.
     *
     * @param bytes The value of one notification.
     * @param now The current time.
     * @return The events decoded from the frames that are now complete.
     */
    fun receive(bytes: Bytes, now: Milliseconds): List<Effect> {
        if (phase != Phase.ACTIVE) {
            return emptyList()
        }
        val step = assembler.feeding(bytes)
        assembler = step.assembler
        val events = step.outputs.flatMap(::events)
        if (step.outputs.any { it is FrameAssembler.Output.Valid }) {
            lastFrameTime = now
            hasSeenFrame = true
            // The scale has taken the identify command.
            identifyRetryDeadline = null
        }
        return (readyEventIfDue() + events).map(Effect::Report)
    }

    /**
     * Does the work that is due at [now]: the identify retry, the notification request,
     * heartbeats when the scale needs them, and the liveness check.
     *
     * @param now The current time.
     * @return The commands to send, or `Lost` when the scale has gone silent.
     */
    fun advance(now: Milliseconds): List<Effect> {
        if (phase != Phase.ACTIVE) {
            return emptyList()
        }
        if (now - lastFrameTime >= timing.livenessTimeout) {
            phase = Phase.CLOSED
            return listOf(Effect.Report(SessionEvent.Lost))
        }
        val commands = identifyRetryIfDue(now) + notificationRequestIfDue(now) + heartbeatIfDue(now)
        return commands.map(Effect::Send) + readyEventIfDue().map(Effect::Report)
    }

    /**
     * Builds the next timer command. Each one carries the next value of the counter.
     *
     * A model that sends timer messages reports only the changes made on the scale itself, so its
     * timer state is unknown from here until its next timer message.
     *
     * @param action What the timer is to do.
     * @return The command to send.
     */
    fun timerCommand(action: TimerAction): Command {
        val command = Command.Timer(action, timerCounter)
        timerCounter = (timerCounter + 1) and COUNTER_MASK
        timerState = null
        awaitsResetReading = awaitsResetReading || action == TimerAction.RESET
        return command
    }

    /** Ends the session. Later calls produce no effects. */
    fun close() {
        phase = Phase.CLOSED
    }

    /**
     * Sends the identify command again when the scale has not answered the last one. A scale
     * that was not ready for the first one would otherwise stay silent.
     */
    private fun identifyRetryIfDue(now: Milliseconds): List<Command> {
        val deadline = identifyRetryDeadline ?: return emptyList()
        return if (now >= deadline) identify(now) else emptyList()
    }

    /** Sends the identify command, and schedules the notification request and the next try. */
    private fun identify(now: Milliseconds): List<Command> {
        notificationRequestDeadline = now + timing.notificationRequestDelay
        identifyRetryDeadline = now + timing.identifyRetryInterval
        return listOf(Command.Identify)
    }

    /** Sends the notification request once its delay has passed. */
    private fun notificationRequestIfDue(now: Milliseconds): List<Command> {
        val deadline = notificationRequestDeadline ?: return emptyList()
        if (now < deadline) {
            return emptyList()
        }
        notificationRequestDeadline = null
        return listOf(notificationRequest)
    }

    /** Sends a heartbeat when one is due. A late heartbeat is not followed by a burst. */
    private fun heartbeatIfDue(now: Milliseconds): List<Command> {
        val deadline = heartbeatDeadline ?: return emptyList()
        if (now < deadline) {
            return emptyList()
        }
        heartbeatDeadline = now + timing.heartbeatInterval
        return listOf(Command.Heartbeat)
    }

    /** Reports `Ready` once: when the notification request has been sent and a frame has arrived. */
    private fun readyEventIfDue(): List<SessionEvent> {
        if (isReady || notificationRequestDeadline != null || !hasSeenFrame) {
            return emptyList()
        }
        isReady = true
        return listOf(SessionEvent.Ready)
    }

    /** Decodes one output of the frame assembler, and keeps the unit of a status message. */
    private fun events(output: FrameAssembler.Output): List<SessionEvent> = when (output) {
        is FrameAssembler.Output.Rejected -> listOf(SessionEvent.FrameRejected(output.failure))
        is FrameAssembler.Output.Valid -> when (MessageType.of(output.frame.type)) {
            MessageType.EVENT -> EventMessage.items(output.frame.payload, timerLength).map(::event)
            MessageType.TIMER -> timerEvents(output.frame.payload)
            MessageType.STATUS -> statusEvents(output.frame.payload)
            else -> emptyList()
        }
    }

    /** Decodes a status message and keeps its unit. */
    private fun statusEvents(payload: Bytes): List<SessionEvent> {
        val reading = StatusMessage.reading(payload, statusUnitIndex) ?: return emptyList()
        statusUnit = reading.unit ?: statusUnit
        return listOf(SessionEvent.Battery(reading.batteryPercent), SessionEvent.Status(reading))
    }

    /**
     * Converts one item of an event message. On the models that need it, the weight takes its
     * decimal places from the unit of the last status message. A timer item without a state byte
     * takes the state of the last timer message.
     */
    private fun event(item: EventItem): SessionEvent = when (item) {
        is EventItem.Weight -> SessionEvent.Weight(
            if (readsDecimalPlacesFromStatus) item.reading.withDecimalPlaces(statusUnit) else item.reading,
        )
        is EventItem.Timer -> {
            val reading = withoutResetResidue(item.reading)
            val timer = if (sendsTimerMessages && reading.state == null) reading.with(timerState) else reading
            lastTimer = timer
            SessionEvent.Timer(timer)
        }
        is EventItem.Battery -> SessionEvent.Battery(item.percent)
    }

    /**
     * Reports the timer as zero after a reset, for as long as the scale repeats the same item with
     * zero minutes and zero seconds. On some models the tenths of that item are not zero: Pearl
     * sends `00 00 02` after every reset, which would read 0.2 seconds.
     */
    private fun withoutResetResidue(reading: TimerReading): TimerReading {
        if (awaitsResetReading && reading.minutes == 0 && reading.seconds == 0) {
            awaitsResetReading = false
            resetResidue = reading
        }
        if (reading != resetResidue) {
            // The timer shows another value: the command has not taken effect yet, or the timer
            // is counting again.
            resetResidue = null
            return reading
        }
        return TimerReading(0, 0, 0, reading.state)
    }

    /**
     * Applies a timer message: the scale tells that its timer started, stopped, or was reset on
     * the scale itself. See section 6.8 of the Acaia Open Protocol.
     *
     * @param payload The payload of the message: a byte to ignore, then the action.
     * @return The last timer reading with its new state, or nothing when no reading has arrived
     *   yet, the model sends no timer messages, or the action is not known.
     */
    private fun timerEvents(payload: Bytes): List<SessionEvent> {
        if (!sendsTimerMessages) {
            return emptyList()
        }
        val action = payload.lastOrNull()?.let(TimerAction::of) ?: return emptyList()
        timerState = when (action) {
            TimerAction.START -> TimerState.RUNNING
            TimerAction.RESET -> TimerState.READY
            TimerAction.STOP -> TimerState.STOPPED
        }
        if (action == TimerAction.RESET) {
            lastTimer = TimerReading.ZERO
        }
        val timer = lastTimer?.with(timerState) ?: return emptyList()
        lastTimer = timer
        return listOf(SessionEvent.Timer(timer))
    }

    private companion object {
        /** Keeps the timer counter within one byte. */
        const val COUNTER_MASK = 0xFF
    }
}
