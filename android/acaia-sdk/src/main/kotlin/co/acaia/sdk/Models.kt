package co.acaia.sdk

import co.acaia.sdk.protocol.ScaleModel
import co.acaia.sdk.protocol.StatusReading
import co.acaia.sdk.protocol.TimerReading
import co.acaia.sdk.protocol.TimerState
import co.acaia.sdk.protocol.WeightReading
import java.math.BigDecimal
import java.time.Instant
import kotlin.time.Duration
import kotlin.time.Duration.Companion.milliseconds

/** The unit of a weight reading. */
public enum class WeightUnit {
    /** Grams. */
    GRAMS,

    /** Ounces. */
    OUNCES,
}

/**
 * A weight reading from a scale.
 *
 * Two readings are equal when their values are numerically equal, as `2.6` and `2.60` are, and
 * their other properties match.
 *
 * @property value The weight in [unit]. Negative when the load is below the tare point. Its scale
 *   is [decimalPlaces].
 * @property unit The unit the scale is set to.
 * @property decimalPlaces The number of digits the scale reports after the decimal point.
 * @property isStable `true` when the weight has settled, `false` while it is still changing.
 */
public data class Weight(
    val value: BigDecimal,
    val unit: WeightUnit,
    val decimalPlaces: Int,
    val isStable: Boolean,
) {
    /** The weight as a floating-point number, for arithmetic such as flow rate. */
    val doubleValue: Double get() = value.toDouble()

    /** Compares [value] by number, not by the scale of the [BigDecimal]. */
    override fun equals(other: Any?): Boolean =
        other is Weight &&
            value.compareTo(other.value) == 0 &&
            unit == other.unit &&
            decimalPlaces == other.decimalPlaces &&
            isStable == other.isStable

    /** Consistent with [equals]: numerically equal values have the same hash code. */
    override fun hashCode(): Int = listOf(value.stripTrailingZeros(), unit, decimalPlaces, isStable).hashCode()

    internal companion object {
        /** Converts a decoded weight item. */
        fun of(reading: WeightReading): Weight =
            Weight(reading.value, reading.unit, reading.decimalPlaces, reading.isStable)
    }
}

/**
 * The timer of a scale.
 *
 * @property elapsed The elapsed time, with a resolution of 0.1 s.
 * @property state The timer state, or `null` when it is not known. Onyx reports the state with
 *   every reading. Pyxis2 reports it when its timer changes on the scale itself, so the state is
 *   `null` before the first such change and again after each timer command of the application.
 *   The other models do not report it.
 */
public data class ScaleTimer(val elapsed: Duration, val state: State?) {
    /** The state of a scale's timer. */
    public enum class State {
        /** The timer is at zero and not counting. */
        READY,

        /** The timer is counting. */
        RUNNING,

        /** The timer is not counting and keeps its value. */
        STOPPED,
    }

    /** The elapsed time in seconds. */
    val elapsedSeconds: Double get() = elapsed.inWholeMilliseconds / MILLISECONDS_PER_SECOND

    internal companion object {
        /** The length of one timer step in milliseconds. */
        private const val MILLISECONDS_PER_TENTH = 100

        /** The number of milliseconds in one second. */
        private const val MILLISECONDS_PER_SECOND = 1_000.0

        /** Converts a decoded timer item. */
        fun of(reading: TimerReading): ScaleTimer {
            val state = when (reading.state) {
                TimerState.READY -> State.READY
                TimerState.RUNNING -> State.RUNNING
                TimerState.STOPPED -> State.STOPPED
                null -> null
            }
            return ScaleTimer((reading.elapsedTenths * MILLISECONDS_PER_TENTH).milliseconds, state)
        }
    }
}

/**
 * The status of a scale.
 *
 * A scale sends its status from time to time, and after [AcaiaScale.requestStatus].
 *
 * @property batteryPercent The battery level in percent, 0 to 100.
 * @property unit The unit the scale is set to, or `null` when the scale does not report it in its
 *   status. Onyx does not: read the unit from [Weight.unit].
 */
public data class ScaleStatus(val batteryPercent: Int, val unit: WeightUnit?) {
    internal companion object {
        /** The highest battery level, in percent. */
        const val FULL_BATTERY: Int = 100

        /** Converts a decoded status message. A battery level above 100 % becomes 100 %. */
        fun of(reading: StatusReading): ScaleStatus =
            ScaleStatus(reading.batteryPercent.coerceAtMost(FULL_BATTERY), reading.unit)
    }
}

/**
 * A scale found by [AcaiaCentral.scan].
 *
 * @property id The Bluetooth address of the scale. On the simulated central, an identifier that
 *   is fixed for the lifetime of the central.
 * @property name The Bluetooth name the scale advertises.
 * @property rssi The signal strength in dBm when the scale was found, or `null` when it is not known.
 */
@ConsistentCopyVisibility
public data class DiscoveredScale internal constructor(
    val id: String,
    val name: String,
    val rssi: Int?,
    /** The model identified from the name. */
    internal val model: ScaleModel,
) {
    /**
     * Whether the scale gets the heartbeat command: the original Pearl, or a Lunar with the same
     * name prefix. See section 5.1 of the Acaia Open Protocol.
     */
    internal val needsHeartbeat: Boolean
        get() = ScaleModel.needsHeartbeat(name)

    public companion object {
        /**
         * Creates a value for previews and tests.
         *
         * [AcaiaCentral.connect] accepts only scales that the current scan reported, so a value
         * created here cannot be connected to unless a scan has found the same scale.
         *
         * @param id The identifier of the scale.
         * @param name The Bluetooth name. It must be the name of a supported model.
         * @param rssi The signal strength in dBm, or `null`.
         * @return `null` when the name is not the name of a supported model.
         */
        public fun of(id: String, name: String, rssi: Int? = null): DiscoveredScale? =
            ScaleModel.fromAdvertisedName(name)?.let { DiscoveredScale(id, name, rssi, it) }
    }

    /**
     * Whether the scale has a timer. Umbra and Umbra Duo have none. A scale whose name begins with
     * `ACAIAS` but not with `ACAIAS-P` is treated as Umbra.
     */
    public val hasTimer: Boolean get() = model.hasTimer
}

/**
 * How often a scale reports the weight, the timer, and the battery level.
 *
 * See section 5.3 of the Acaia Open Protocol. Not every model follows every interval: the rate of
 * the updates shows what the connected scale does. A value outside its range becomes the nearest
 * end of the range when it is sent, and a value between two steps is rounded.
 *
 * @property weight The time between two weight reports in seconds, from 0.1 to 25.5, in steps of 0.1.
 * @property timer The time between two timer reports in seconds, from 0.1 to 25.5, in steps of 0.1.
 * @property battery The time between two battery reports in seconds, from 10 to 2550, in steps of 10.
 */
public data class EventIntervals(
    val weight: Double = 0.1,
    val timer: Double = 0.5,
    val battery: Double = 20.0,
) {
    public companion object {
        /**
         * The intervals a new connection starts with: the weight every 0.1 seconds, the timer
         * every 0.5 seconds, and the battery level every 20 seconds.
         */
        public val STANDARD: EventIntervals = EventIntervals()
    }
}

/**
 * The bytes of one Bluetooth write or one Bluetooth notification, for diagnostics.
 *
 * A packet is not always one frame: a frame from the scale can be split over several
 * notifications, and one notification can hold more than one frame. Packets from the scale can
 * also hold messages that this SDK does not decode. The Acaia Open Protocol describes the ones it
 * does.
 *
 * @property direction The direction of the packet.
 * @property timestamp When the SDK wrote or received the packet.
 */
public class RawPacket(
    public val direction: Direction,
    bytes: ByteArray,
    public val timestamp: Instant = Instant.now(),
) {
    /** The direction of a packet. */
    public enum class Direction {
        /** Written by the SDK to the scale. */
        SENT,

        /** Notified by the scale. */
        RECEIVED,
    }

    /** A private copy, so that the packet cannot change after it was created. */
    private val stored: ByteArray = bytes.copyOf()

    /** The bytes of the packet. Each read returns a new copy. */
    public val bytes: ByteArray get() = stored.copyOf()

    /** The bytes in uppercase hexadecimal, separated by spaces, for example `EF DD 00 02 00 02 00`. */
    public val hexString: String
        get() = stored.joinToString(" ") { byte ->
            val value = byte.toInt() and BYTE_MASK
            "${HEX_DIGITS[value shr NIBBLE_BITS]}${HEX_DIGITS[value and NIBBLE_MASK]}"
        }

    override fun equals(other: Any?): Boolean = other is RawPacket &&
        other.direction == direction && other.stored.contentEquals(stored) && other.timestamp == timestamp

    override fun hashCode(): Int = (direction.hashCode() * 31 + stored.contentHashCode()) * 31 + timestamp.hashCode()

    override fun toString(): String = "RawPacket(direction=$direction, bytes=$hexString, timestamp=$timestamp)"

    private companion object {
        /** The hexadecimal digits, independent of the locale. */
        const val HEX_DIGITS = "0123456789ABCDEF"

        /** The mask that keeps the low eight bits of a value. */
        const val BYTE_MASK = 0xFF

        /** The number of bits in one hexadecimal digit. */
        const val NIBBLE_BITS = 4

        /** The mask that keeps the low four bits of a value. */
        const val NIBBLE_MASK = 0x0F
    }
}

/** Why a connection to a scale ended. */
public enum class DisconnectReason {
    /** The application disconnected, or cancelled the connection attempt. */
    REQUESTED,

    /** The link dropped, or the scale stopped sending data. */
    CONNECTION_LOST,
}

/** The state of the connection to a scale. */
public sealed interface ConnectionState {
    /** The scale is connected and sending data. */
    public data object Connected : ConnectionState

    /**
     * The connection ended. An [AcaiaScale] does not reconnect; connect again to get a new one.
     *
     * @property reason Why the connection ended.
     */
    public data class Disconnected(val reason: DisconnectReason) : ConnectionState
}
