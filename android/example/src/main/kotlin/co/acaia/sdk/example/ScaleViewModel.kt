package co.acaia.sdk.example

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import co.acaia.sdk.AcaiaScale
import co.acaia.sdk.ConnectionState
import co.acaia.sdk.DisconnectReason
import co.acaia.sdk.EventIntervals
import co.acaia.sdk.RawPacket
import co.acaia.sdk.ScaleStatus
import co.acaia.sdk.ScaleTimer
import co.acaia.sdk.Weight
import co.acaia.sdk.WeightUnit
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.launch
import java.math.RoundingMode
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale
import kotlin.math.roundToLong

/**
 * One line of the raw data log.
 *
 * @property id The position of the line in the log, counted from the first packet.
 * @property time When the packet was written or received, as hours, minutes, seconds, and milliseconds.
 * @property isSent Whether the app wrote the packet. Otherwise the scale sent it.
 * @property hex The bytes of the packet in hexadecimal.
 */
data class LoggedPacket(val id: Int, val time: String, val isSent: Boolean, val hex: String)

/**
 * The state of the scale screen: the latest readings of one connected scale, and its commands.
 *
 * [ScanViewModel] creates one for each connection and keeps it until the connection ends, so the
 * log, the intervals, and the pause survive a rotation and a return to the list. The screen
 * collects the readings with [observeReadings] only while it is visible. The log follows the raw
 * packets for the whole connection.
 *
 * @param scale The connected scale.
 * @param scope Collects the raw packets. Their flow ends when the scale disconnects.
 */
class ScaleViewModel(private val scale: AcaiaScale, scope: CoroutineScope) {
    /** The identifier of the scale. */
    val id: String = scale.id

    /** The Bluetooth name of the scale. */
    val name: String = scale.name

    /** The latest weight, or `null` before the first reading. */
    var weight: Weight? by mutableStateOf(null)
        private set

    /** The latest timer reading, or `null` before the first reading. */
    var timer: ScaleTimer? by mutableStateOf(null)
        private set

    /** The latest battery level in percent, or `null` before the first reading. */
    var battery: Int? by mutableStateOf(null)
        private set

    /** The latest status, or `null` before the scale has sent one. */
    var status: ScaleStatus? by mutableStateOf(null)
        private set

    /** The intervals last asked for. A new screen starts with the ones the app connects with. */
    var intervals: EventIntervals by mutableStateOf(ScanViewModel.EVENT_INTERVALS)
        private set

    /** Whether the scale disconnected by itself. The screen shows an alert and closes. */
    var connectionWasLost: Boolean by mutableStateOf(false)
        private set

    /** The last command error, as text for the user. */
    var errorMessage: String? by mutableStateOf(null)
        private set

    /** The raw data log: the newest packets written to the scale and received from it. */
    var log: List<LoggedPacket> by mutableStateOf(emptyList())
        private set

    /** Whether the log is paused. A paused log ignores new packets, so that it can be read. */
    var isLogPaused: Boolean by mutableStateOf(false)

    /** The number of packets logged so far, used to number the lines. */
    private var loggedPacketCount = 0

    init {
        scope.launch { observeRawPackets() }
        scope.launch { observeConnection() }
    }

    /**
     * Follows the weight, the timer, the battery level, and the status until the coroutine is
     * cancelled. Each flow starts with its latest value, so the screen is up to date as soon as it
     * collects again.
     */
    suspend fun observeReadings(): Unit = coroutineScope {
        launch { scale.weightUpdates.collect { weight = it } }
        launch { scale.timerUpdates.collect { timer = it } }
        launch { scale.batteryUpdates.collect { battery = it } }
        // The scale sends its status by itself and after requestStatus().
        launch { scale.statusUpdates.collect { status = it } }
    }

    /** Follows the connection state, so that the screen can say that the link dropped. */
    private suspend fun observeConnection() {
        scale.connectionStates.collect {
            if (it == ConnectionState.Disconnected(DisconnectReason.CONNECTION_LOST)) {
                connectionWasLost = true
            }
        }
    }

    /**
     * Follows the raw packets and adds them to the log.
     *
     * The flow starts with the recent packets, so the log also shows the connection sequence.
     */
    private suspend fun observeRawPackets() {
        scale.rawPackets.collect { packet ->
            if (!isLogPaused) {
                append(packet)
            }
        }
    }

    /** Empties the log. */
    fun clearLog() {
        log = emptyList()
    }

    /** Sets the current weight as zero. */
    suspend fun tare(): Unit = perform { it.tare() }

    /** Starts the timer. */
    suspend fun startTimer(): Unit = perform { it.startTimer() }

    /** Stops the timer. */
    suspend fun stopTimer(): Unit = perform { it.stopTimer() }

    /** Returns the timer to zero. */
    suspend fun resetTimer(): Unit = perform { it.resetTimer() }

    /** Asks the scale for its status. The answer arrives through [observeStatus]. */
    suspend fun requestStatus(): Unit = perform { it.requestStatus() }

    /**
     * Asks the scale to report at other intervals. The scale does not confirm it: the rates of the
     * weight and timer readings show the result.
     */
    suspend fun setIntervals(changed: EventIntervals) {
        perform { it.setEventIntervals(changed) }
        intervals = changed
    }

    /** Adds one packet to the log, keeping the newest lines. */
    private fun append(packet: RawPacket) {
        loggedPacketCount += 1
        val line = LoggedPacket(
            id = loggedPacketCount,
            time = LOG_TIME_FORMAT.format(packet.timestamp),
            isSent = packet.direction == RawPacket.Direction.SENT,
            hex = packet.hexString,
        )
        log = (log + line).takeLast(MAX_LOG_LINES)
    }

    /** Sends one command and keeps the error, if any, for the screen to show. */
    private suspend fun perform(command: suspend (AcaiaScale) -> Unit) {
        try {
            command(scale)
            errorMessage = null
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (failure: Exception) {
            errorMessage = ScanViewModel.describe(failure)
        }
    }

    // Text for the screen.

    /** The weight with the number of decimal places the scale reports, or a placeholder. */
    val weightText: String
        get() = weight?.let { it.value.setScale(it.decimalPlaces, RoundingMode.HALF_EVEN).toPlainString() } ?: "—"

    /** The unit of the weight. */
    val unitText: String get() = if (weight?.unit == WeightUnit.OUNCES) "oz" else "g"

    /** The latest status: the battery level and, when the scale reports it, the unit. */
    val statusText: String
        get() {
            val current = status ?: return "Status: —"
            val unit = current.unit?.let { if (it == WeightUnit.OUNCES) ", oz" else ", g" } ?: ""
            return "Status: battery ${current.batteryPercent} %$unit"
        }

    /** The elapsed time as minutes, seconds, and tenths, or a note that the scale has no timer. */
    val timerText: String
        get() {
            if (!scale.hasTimer) {
                return "No timer"
            }
            val tenths = ((timer?.elapsed?.inWholeMilliseconds ?: 0L) / 100.0).roundToLong()
            return String.format(Locale.ROOT, "%d:%02d.%d", tenths / 600, tenths / 10 % 60, tenths % 10)
        }

    /**
     * Whether the start command has an effect now. Scales without a timer state accept every
     * command, and scales without a timer none.
     */
    val canStartTimer: Boolean get() = timerAccepts(ScaleTimer.State.READY)

    /** Whether the stop command has an effect now. */
    val canStopTimer: Boolean get() = timerAccepts(ScaleTimer.State.RUNNING)

    /** Whether the reset command has an effect now. */
    val canResetTimer: Boolean get() = timerAccepts(ScaleTimer.State.STOPPED)

    /** Whether a timer command that acts in [state] has an effect now. */
    private fun timerAccepts(state: ScaleTimer.State): Boolean =
        scale.hasTimer && timer?.state.let { it == null || it == state }

    companion object {
        /** The most lines the raw data log keeps. Onyx sends about eleven packets per second. */
        const val MAX_LOG_LINES: Int = 300

        /** The weight and timer intervals the screen offers, in seconds. */
        val INTERVAL_CHOICES: List<Double> = listOf(0.1, 0.2, 0.5, 1.0)

        /** Formats the time of a log line. */
        private val LOG_TIME_FORMAT: DateTimeFormatter =
            DateTimeFormatter.ofPattern("HH:mm:ss.SSS").withZone(ZoneId.systemDefault())
    }
}
