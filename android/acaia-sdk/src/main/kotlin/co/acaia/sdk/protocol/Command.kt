package co.acaia.sdk.protocol

import co.acaia.sdk.EventIntervals
import kotlin.math.abs
import kotlin.math.floor
import kotlin.math.sign

/**
 * What a timer command asks the scale to do.
 *
 * @property raw The action byte of the command.
 */
internal enum class TimerAction(val raw: Int) {
    /** Start counting. */
    START(0x00),

    /** Return to zero and to the ready state. */
    RESET(0x01),

    /** Stop counting and keep the value. */
    STOP(0x02),
    ;

    internal companion object {
        /** The action with an action byte, or `null` when the byte is not one of them. */
        fun of(raw: Int): TimerAction? = entries.firstOrNull { it.raw == raw }
    }
}

/**
 * A command an application sends to a scale.
 *
 * These are the only messages the SDK sends. See section 5 of the Acaia Open Protocol.
 */
internal sealed interface Command {
    /** Tells the scale the application is still connected. Sent every 2 seconds. */
    data object Heartbeat : Command

    /** Identifies the application to the scale. */
    data object Identify : Command

    /** Sets the current weight as zero. */
    data object Tare : Command

    /**
     * The notification request: asks the scale to send event messages at the given intervals,
     * the weight and the timer in tenths of a second, the battery level in tens of seconds.
     */
    data class Intervals(val weight: Int, val battery: Int, val timer: Int) : Command

    /**
     * Starts, stops, or resets the timer. [counter] is the first payload byte, which goes up by
     * one with every timer command of a connection.
     */
    data class Timer(val action: TimerAction, val counter: Int = 0) : Command

    /** Asks the scale to send a status message. */
    data object StatusRequest : Command

    /** The frame to write to the scale for this command. */
    val frame: Frame
        get() = when (this) {
            Heartbeat -> Frame(MessageType.HEARTBEAT.raw, HEARTBEAT_PAYLOAD)
            Identify -> Frame(MessageType.IDENTIFY.raw, IDENTITY)
            is Intervals -> Frame(MessageType.EVENT.raw, notificationRequestPayload(weight, battery, timer))
            Tare -> Frame(MessageType.TARE.raw, listOf(LEADING_BYTE))
            is Timer -> Frame(MessageType.TIMER.raw, listOf(counter, action.raw))
            StatusRequest -> Frame(MessageType.STATUS_REQUEST.raw, listOf(LEADING_BYTE))
        }

    companion object {
        /** The identification string every application sends. */
        private val IDENTITY: Bytes = "012345678901234".toByteArray(Charsets.UTF_8).toBytes()

        /** The unit of the weight and timer intervals, in seconds. */
        private const val TENTH_OF_SECOND = 0.1

        /** The unit of the battery interval, in seconds. */
        private const val TEN_SECONDS = 10.0

        /** The constant payload of the heartbeat. */
        private val HEARTBEAT_PAYLOAD: Bytes = listOf(0x02, 0x00)

        /** The first payload byte of the tare and status request commands. It is always zero. */
        private const val LEADING_BYTE = 0x00

        /** The largest number of units an interval byte holds. */
        private const val MAX_UNITS = 255

        /**
         * The notification request with the standard intervals: the weight every 0.1 seconds, the
         * battery level every 20 seconds, and the timer every 0.5 seconds.
         */
        val NOTIFICATION_REQUEST: Command = eventIntervals(EventIntervals.STANDARD)

        /**
         * The command that asks for event messages at the given intervals.
         *
         * @param intervals The intervals in seconds. Each one is rounded to its unit and kept
         *   between 1 and 255 units.
         */
        fun eventIntervals(intervals: EventIntervals): Command = Intervals(
            weight = intervalByte(intervals.weight, TENTH_OF_SECOND),
            battery = intervalByte(intervals.battery, TEN_SECONDS),
            timer = intervalByte(intervals.timer, TENTH_OF_SECOND),
        )

        /**
         * Converts an interval in seconds to a number of units.
         *
         * @param seconds The interval. It is rounded to a whole number of units, halves away from
         *   zero.
         * @param unit The length of one unit in seconds.
         * @return The units, kept between 1 and 255. A value that is not a number gives 1.
         */
        fun intervalByte(seconds: Double, unit: Double): Int {
            val ratio = seconds / unit
            val units = sign(ratio) * floor(abs(ratio) + 0.5)
            if (!(units >= 1)) {
                return 1
            }
            return if (units >= MAX_UNITS) MAX_UNITS else units.toInt()
        }

        /** The payload of the notification request for intervals in the units of the protocol. */
        private fun notificationRequestPayload(weight: Int, battery: Int, timer: Int): Bytes =
            listOf(0x09, 0x00, weight, 0x01, battery, 0x02, timer, 0x03, 0x04)
    }
}
