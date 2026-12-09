package co.acaia.sdk

import co.acaia.sdk.protocol.Bytes
import co.acaia.sdk.protocol.Command
import co.acaia.sdk.protocol.TimerAction
import co.acaia.sdk.protocol.toByteArray
import co.acaia.sdk.session.Milliseconds
import co.acaia.sdk.session.SessionClock
import co.acaia.sdk.session.SessionCore
import co.acaia.sdk.session.SessionEvent
import co.acaia.sdk.session.SessionTiming
import co.acaia.sdk.support.Broadcaster
import co.acaia.sdk.support.Log
import co.acaia.sdk.transport.ScaleLink
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineExceptionHandler
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlin.coroutines.ContinuationInterceptor
import kotlin.coroutines.CoroutineContext

/**
 * A connected Acaia scale.
 *
 * Get one from [AcaiaCentral.connect]. Read the weight, the timer, the battery level, and the
 * status from the update flows, and send the tare and timer commands with the functions.
 *
 * ```kotlin
 * val scale = central.connect(discovered)
 * scale.weightUpdates.collect { weight ->
 *     println("${weight.value} ${weight.isStable}")
 * }
 * ```
 *
 * Each collection of an update flow first receives the latest value, then each later one, and
 * completes when the connection ends. A collection that starts after the connection ended
 * receives the last value and then completes.
 *
 * A scale does not reconnect: after [ConnectionState.Disconnected], connect again. Call
 * [disconnect] when the application no longer needs the scale; the connection stays open until
 * then, or until the link drops.
 *
 * The functions can be called from any thread. The scale runs its work one task at a time.
 */
public class AcaiaScale internal constructor(
    scale: DiscoveredScale,
    /** The channel to the scale. */
    private val link: ScaleLink,
    timing: SessionTiming,
    /** The source of time for the connection sequence, heartbeats, and the liveness check. */
    private val clock: SessionClock,
    intervals: EventIntervals,
    context: CoroutineContext,
) {
    /** The stage of the connection. */
    private enum class Phase {
        /** Created, and [start] has not been called. */
        IDLE,

        /** The connection sequence is running. */
        CONNECTING,

        /** The scale is sending data. */
        CONNECTED,

        /** The connection ended. */
        DISCONNECTED,
    }

    /** The identifier of the scale, equal to [DiscoveredScale.id]. */
    public val id: String = scale.id

    /** The Bluetooth name of the scale. */
    public val name: String = scale.name

    /** Whether the scale has a timer, equal to [DiscoveredScale.hasTimer]. Without one, the timer functions do nothing. */
    public val hasTimer: Boolean = scale.hasTimer

    /**
     * Runs the reader, the writer, and the timekeeper. An exception that none of them catches is
     * logged instead of ending the application.
     */
    private val scope = CoroutineScope(
        context + SupervisorJob(context[Job]) + CoroutineExceptionHandler { _, error ->
            Log.session.error("a task of the session with ${scale.name} failed", error)
        },
    )

    /** The dispatcher that confines the mutable state below. It runs one task at a time. */
    private val confined = context[ContinuationInterceptor] as? CoroutineDispatcher ?: Dispatchers.Default

    /** The commands waiting to be written, in order. */
    private val outbox = Channel<Command>(Channel.UNLIMITED)

    /** Delivers weight readings. */
    private val weights = Broadcaster<Weight>()

    /** Delivers timer readings. */
    private val timers = Broadcaster<ScaleTimer>()

    /** Delivers battery levels. */
    private val batteries = Broadcaster<Int>()

    /** Delivers status messages. */
    private val statuses = Broadcaster<ScaleStatus>()

    /** Delivers connection states. */
    private val states = Broadcaster<ConnectionState>()

    /**
     * Delivers the raw packets, and replays the recent ones so that a new subscriber also sees
     * the connection sequence.
     */
    private val packets = Broadcaster<RawPacket>(replayCount = Broadcaster.BUFFER_SIZE)

    /** The protocol logic of the connection. */
    private val core = SessionCore(scale.model, scale.needsHeartbeat, timing, intervals)

    /** The stage of the connection. Written on [confined] only, read from any thread. */
    @Volatile
    private var phase = Phase.IDLE

    /** The coroutines that read and write. */
    private var tasks: List<Job> = emptyList()

    /** The coroutine that waits for the next deadline of the session. */
    private var timekeeper: Job? = null

    /** Completed when the connection sequence completes or fails. */
    private val ready = CompletableDeferred<Unit>()

    /** Closes the link. Set when the connection ends, so that every caller can wait for it. */
    private var closeJob: Job? = null

    /** The battery level delivered most recently. */
    private var lastBattery: Int? = null

    /** When the writer last finished writing a timer command, or `null` before the first one. */
    private var lastTimerCommand: Milliseconds? = null

    // region Reading

    /** Whether the scale is connected. */
    public val isConnected: Boolean get() = phase == Phase.CONNECTED

    /** The weight, each time the scale reports it. Onyx reports about ten times per second. */
    public val weightUpdates: Flow<Weight> get() = weights.stream()

    /**
     * The timer, each time the scale reports it. See [ScaleTimer.state] for the models that report
     * the timer state.
     */
    public val timerUpdates: Flow<ScaleTimer> get() = timers.stream()

    /** The battery level in percent, 0 to 100, each time it changes. */
    public val batteryUpdates: Flow<Int> get() = batteries.stream()

    /**
     * The status, each time the scale reports it.
     *
     * Onyx reports it about once per second. To get the status from a scale that reports it less
     * often, call [requestStatus].
     */
    public val statusUpdates: Flow<ScaleStatus> get() = statuses.stream()

    /** The connection state, each time it changes. */
    public val connectionStates: Flow<ConnectionState> get() = states.stream()

    /**
     * The raw bytes of every write to the scale and every notification from it, for diagnostics
     * and for learning the protocol. Each collection starts with the most recent packets, which
     * right after connecting include the connection sequence.
     *
     * The SDK has no way to send bytes of your own: packets are for reading only.
     */
    public val rawPackets: Flow<RawPacket> get() = packets.stream()

    // endregion

    // region Commands

    /**
     * Sets the current weight as zero.
     *
     * The scale does not confirm the command. The weight updates show the result.
     *
     * @throws AcaiaException.NotConnected when the scale is not connected.
     */
    public suspend fun tare(): Unit = send { Command.Tare }

    /**
     * Starts the timer.
     *
     * On Onyx and Pyxis2, the timer starts only from the ready state. To restart a stopped timer,
     * call [resetTimer] first, and then this function.
     *
     * The scale can miss a timer command that directly follows another one, so the SDK writes each
     * timer command at least 250 ms after the previous one. On a scale without a timer, such as
     * Umbra (see [hasTimer]), the timer functions do nothing.
     *
     * @throws AcaiaException.NotConnected when the scale is not connected.
     */
    public suspend fun startTimer(): Unit = sendTimer(TimerAction.START)

    /**
     * Stops the timer. The timer keeps its value.
     *
     * @throws AcaiaException.NotConnected when the scale is not connected.
     */
    public suspend fun stopTimer(): Unit = sendTimer(TimerAction.STOP)

    /**
     * Returns the timer to zero and to the ready state.
     *
     * @throws AcaiaException.NotConnected when the scale is not connected.
     */
    public suspend fun resetTimer(): Unit = sendTimer(TimerAction.RESET)

    /**
     * Sets how often the scale reports the weight, the timer, and the battery level.
     *
     * A new connection starts with the intervals given to [AcaiaCentral.connect]. Use this
     * function to change them later. The scale does not confirm the command. The rates of
     * [weightUpdates], [timerUpdates], and [batteryUpdates] show the result.
     *
     * @param intervals The intervals to ask for.
     * @throws AcaiaException.NotConnected when the scale is not connected.
     */
    public suspend fun setEventIntervals(intervals: EventIntervals): Unit = send { Command.eventIntervals(intervals) }

    /**
     * Asks the scale for its status.
     *
     * The scale answers with a status message, which [statusUpdates] and [batteryUpdates] deliver.
     *
     * @throws AcaiaException.NotConnected when the scale is not connected.
     */
    public suspend fun requestStatus(): Unit = send { Command.StatusRequest }

    /**
     * Ends the connection and returns when the link is closed. Disconnecting a disconnected scale
     * does nothing.
     *
     * It also ends the connection when the calling coroutine is cancelled, so that it can be
     * called from a `finally` block or while a scope shuts down.
     */
    public suspend fun disconnect(): Unit = withContext(NonCancellable + confined) { end(DisconnectReason.REQUESTED) }

    // endregion

    // region Lifecycle

    /**
     * Runs the connection sequence and returns when the scale is sending data.
     *
     * @throws AcaiaException.ConnectionLost when the scale does not answer.
     * @throws CancellationException when the calling coroutine is cancelled. The attempt ends.
     */
    internal suspend fun start() {
        // Whether this call began the session. Written on [confined] before the caller resumes.
        var began = false
        try {
            withContext(confined) {
                if (phase != Phase.IDLE) {
                    throw AcaiaException.ConnectionFailed()
                }
                began = true
                phase = Phase.CONNECTING
                Log.session.info("starting session with $name")
                apply(core.start(clock.now))
                launchTasks()
            }
            ready.await()
            // A cancellation that arrived just after the scale became ready ends the session, so
            // that the caller never receives a scale that is already disconnected.
            currentCoroutineContext().ensureActive()
        } catch (failure: Throwable) {
            // The attempt failed or was cancelled, possibly before the session began: the link is
            // closed all the same, and this returns only once it is. A second call to start()
            // leaves the session of the first one alone.
            if (began || phase == Phase.IDLE) {
                withContext(NonCancellable + confined) { end(DisconnectReason.REQUESTED) }
            }
            throw failure
        }
    }

    /** Starts the coroutines that read from the link, write to it, and keep time. */
    private fun launchTasks() {
        val reader = scope.launch {
            try {
                link.incoming.collect { receive(it) }
            } catch (cancellation: CancellationException) {
                throw cancellation
            } catch (error: Exception) {
                Log.session.error("reading from $name failed", error)
            }
            end(DisconnectReason.CONNECTION_LOST)
        }
        val writer = scope.launch {
            for (command in outbox) {
                val bytes = command.frame.bytes
                paceTimerCommand(command)
                try {
                    link.write(bytes)
                } catch (cancellation: CancellationException) {
                    throw cancellation
                } catch (error: Exception) {
                    writeFailed(command, error)
                    return@launch
                }
                recordTimerCommand(command)
                packets.send(RawPacket(RawPacket.Direction.SENT, bytes.toByteArray()))
            }
        }
        tasks = listOf(reader, writer)
        launchTimekeeper()
    }

    /** Starts the coroutine that keeps time, replacing the one that is running. */
    private fun launchTimekeeper() {
        timekeeper?.cancel()
        timekeeper = scope.launch {
            try {
                while (true) {
                    val deadline = core.nextDeadline ?: break
                    // Cancellation while sleeping means the session ended, or a newer timekeeper took over.
                    clock.sleepUntil(deadline)
                    advance()
                }
            } catch (cancellation: CancellationException) {
                throw cancellation
            } catch (error: Exception) {
                // Without the timekeeper, the heartbeat and the liveness check would stop unnoticed.
                Log.session.error("keeping time for $name failed", error)
                end(DisconnectReason.CONNECTION_LOST)
            }
        }
    }

    /**
     * Ends the connection and tells every subscriber. Returns when the link is closed, also for a
     * caller that arrives while another one is closing it. Call on [confined].
     */
    private suspend fun end(reason: DisconnectReason) {
        if (phase != Phase.DISCONNECTED) {
            tearDown(reason)
        }
        closeJob?.join()
    }

    /** Stops the session, tells every subscriber, and starts closing the link. */
    private fun tearDown(reason: DisconnectReason) {
        phase = Phase.DISCONNECTED
        Log.session.info("session with $name ended: $reason")
        core.close()
        // Cancelling the coroutine that runs this function takes effect at its next suspension,
        // after this function has returned.
        tasks.forEach { it.cancel() }
        tasks = emptyList()
        timekeeper?.cancel()
        timekeeper = null
        outbox.close()
        states.send(ConnectionState.Disconnected(reason))
        finishStreams()
        val error = if (reason == DisconnectReason.REQUESTED) {
            CancellationException("The connection attempt was cancelled.")
        } else {
            AcaiaException.ConnectionLost()
        }
        ready.completeExceptionally(error)
        closeJob = scope.launch { link.close() }
    }

    /** Ends every update flow. */
    private fun finishStreams() {
        listOf(weights, timers, batteries, statuses, states, packets).forEach { it.finish() }
    }

    // endregion

    // region Session

    /**
     * Queues a command from the application. The command is built only when the scale is
     * connected, and nothing is queued when it builds none.
     */
    private suspend fun send(command: () -> Command?): Unit = withContext(confined) {
        if (phase != Phase.CONNECTED) {
            throw AcaiaException.NotConnected()
        }
        val built = command() ?: return@withContext
        Log.session.info("sending $built to $name")
        outbox.trySend(built)
    }

    /** Queues a timer command, unless the scale has no timer. */
    private suspend fun sendTimer(action: TimerAction): Unit = send {
        if (hasTimer) {
            core.timerCommand(action)
        } else {
            Log.session.info("$name has no timer, so the timer command $action is not sent")
            null
        }
    }

    /**
     * Waits until a timer command can be written, at least [TIMER_COMMAND_SPACING] after the
     * previous one. Other commands do not wait. Call on [confined].
     */
    private suspend fun paceTimerCommand(command: Command) {
        if (command !is Command.Timer) {
            return
        }
        lastTimerCommand?.let { clock.sleepUntil(it + TIMER_COMMAND_SPACING + CLOCK_STEP) }
    }

    /**
     * Notes when a timer command was written. The spacing counts from the end of the write, so
     * that a write delayed after its wait cannot bring the next command closer. Call on [confined].
     */
    private fun recordTimerCommand(command: Command) {
        if (command is Command.Timer) {
            lastTimerCommand = clock.now
        }
    }

    /** Passes received bytes to the session. */
    private suspend fun receive(bytes: Bytes) {
        packets.send(RawPacket(RawPacket.Direction.RECEIVED, bytes.toByteArray()))
        val deadline = core.nextDeadline
        val effects = core.receive(bytes, clock.now)
        // A received frame only moves the deadlines later today. Should one ever bring the next
        // deadline forward, the timekeeper, asleep until the old one, starts again.
        val next = core.nextDeadline
        if (deadline != null && next != null && next < deadline) {
            launchTimekeeper()
        }
        apply(effects)
    }

    /** Lets the session do the work that is due now. */
    private suspend fun advance() {
        apply(core.advance(clock.now))
    }

    /** Carries out what the session asks for. */
    private suspend fun apply(effects: List<SessionCore.Effect>) {
        for (effect in effects) {
            when (effect) {
                // The outbox has no limit, so queuing never fails while it is open.
                is SessionCore.Effect.Send -> outbox.trySend(effect.command)
                is SessionCore.Effect.Report -> handle(effect.event)
            }
        }
    }

    /** Publishes one event of the session. */
    private suspend fun handle(event: SessionEvent) {
        when (event) {
            SessionEvent.Ready -> becomeConnected()
            is SessionEvent.Weight -> weights.send(Weight.of(event.reading))
            is SessionEvent.Timer -> timers.send(ScaleTimer.of(event.reading))
            is SessionEvent.Battery -> publishBattery(event.percent)
            is SessionEvent.Status -> statuses.send(ScaleStatus.of(event.reading))
            is SessionEvent.FrameRejected -> Log.session.error("rejected a frame from $name: ${event.failure}")
            SessionEvent.Lost -> {
                Log.session.error("$name stopped sending data")
                end(DisconnectReason.CONNECTION_LOST)
            }
        }
    }

    /** Marks the connection sequence as complete. */
    private fun becomeConnected() {
        if (phase != Phase.CONNECTING) {
            return
        }
        phase = Phase.CONNECTED
        Log.session.info("$name is connected")
        states.send(ConnectionState.Connected)
        ready.complete(Unit)
    }

    /** Publishes the battery level when it changed. A level above 100 % is reported as 100 %. */
    private fun publishBattery(percent: Int) {
        val level = percent.coerceAtMost(ScaleStatus.FULL_BATTERY)
        if (level == lastBattery) {
            return
        }
        lastBattery = level
        batteries.send(level)
    }

    /** Ends the connection after a write failed. */
    private suspend fun writeFailed(command: Command, error: Exception) {
        Log.session.error("writing $command to $name failed", error)
        end(DisconnectReason.CONNECTION_LOST)
    }

    // endregion

    internal companion object {
        /**
         * The shortest time between two timer commands, in milliseconds. A scale can miss a timer
         * command that directly follows another one. See section 5.5 of the Acaia Open Protocol.
         */
        const val TIMER_COMMAND_SPACING: Milliseconds = 250

        /**
         * The step of the session's clock, in milliseconds. The clock drops the fraction of each
         * time, so two times that it gives 250 ms apart can be almost one step closer. The wait
         * between two timer commands is one step longer for that reason.
         */
        private const val CLOCK_STEP: Milliseconds = 1
    }
}
