package co.acaia.sdk.protocol

import co.acaia.sdk.WeightUnit
import java.math.BigDecimal
import java.math.BigInteger

/**
 * The state of the scale's timer.
 *
 * @property raw The state byte of a timer item.
 */
internal enum class TimerState(val raw: Int) {
    /** The timer is at zero and not counting. */
    READY(0x00),

    /** The timer is counting. */
    RUNNING(0x01),

    /** The timer is not counting and keeps its value. */
    STOPPED(0x02),
    ;

    internal companion object {
        /** The state with a state byte, or `null` when the byte is not one of them. */
        fun of(raw: Int): TimerState? = entries.firstOrNull { it.raw == raw }
    }
}

/**
 * The length in bytes of the timer item, which depends on the scale model.
 *
 * @property length The number of data bytes.
 */
internal enum class TimerItemLength(val length: Int) {
    /** Minutes, seconds, and tenths. */
    WITHOUT_STATE(3),

    /** Minutes, seconds, tenths, and the timer state. */
    WITH_STATE(4),
    ;

    internal companion object {
        /** The value with a length, or `null` when no value has it. */
        fun of(length: Int): TimerItemLength? = entries.firstOrNull { it.length == length }
    }
}

/**
 * A weight item from an event message. See section 6.2 of the Acaia Open Protocol.
 *
 * @property rawValue The unsigned 32-bit integer value the scale sent.
 * @property decimalPlaces The number of decimal places in [rawValue].
 * @property isStable Whether the weight has settled.
 * @property isNegative Whether the weight is below zero.
 */
internal data class WeightReading(
    val rawValue: Long,
    val decimalPlaces: Int,
    val isStable: Boolean,
    val isNegative: Boolean,
) {
    /** The unit, which the scale indicates through the number of decimal places. */
    val unit: WeightUnit get() = if (decimalPlaces >= OUNCES_DECIMAL_PLACES) WeightUnit.OUNCES else WeightUnit.GRAMS

    /** The signed weight in [unit]. A zero weight is never negative. */
    val value: BigDecimal
        get() {
            val magnitude = BigDecimal(BigInteger.valueOf(rawValue), decimalPlaces)
            return if (isNegative && rawValue != 0L) magnitude.negate() else magnitude
        }

    /**
     * Returns this reading with the decimal places that Cinco and Pyxis use for a unit.
     *
     * These two models send a wrong number of decimal places in the weight item. The unit in
     * their status message gives the right one. See section 6.7 of the Acaia Open Protocol.
     *
     * @param statusUnit The unit from the last status message.
     */
    fun withDecimalPlaces(statusUnit: WeightUnit): WeightReading = copy(
        decimalPlaces = if (statusUnit == WeightUnit.OUNCES) STATUS_OUNCES_DECIMAL_PLACES else STATUS_GRAMS_DECIMAL_PLACES,
    )

    internal companion object {
        /** The largest number of decimal places a valid weight item can have. */
        const val MAX_DECIMAL_PLACES: Int = 5

        /** The number of decimal places from which a reading is in ounces. */
        private const val OUNCES_DECIMAL_PLACES = 3

        /** The decimal places of a weight in grams on Cinco and Pyxis. */
        private const val STATUS_GRAMS_DECIMAL_PLACES = 2

        /** The decimal places of a weight in ounces on Cinco and Pyxis. */
        private const val STATUS_OUNCES_DECIMAL_PLACES = 4
    }
}

/**
 * A timer item from an event message. See section 6.3 of the Acaia Open Protocol.
 *
 * @property minutes Whole minutes elapsed.
 * @property seconds Seconds elapsed within the current minute.
 * @property tenths Tenths of a second elapsed within the current second.
 * @property state The timer state. `null` when the scale model sends no state byte, and also when
 *   the state byte holds a value this SDK does not know.
 */
internal data class TimerReading(val minutes: Int, val seconds: Int, val tenths: Int, val state: TimerState?) {
    /** The elapsed time in tenths of a second. */
    val elapsedTenths: Int get() = (minutes * SECONDS_PER_MINUTE + seconds) * TENTHS_PER_SECOND + tenths

    /** Returns this reading with another state. */
    fun with(state: TimerState?): TimerReading = copy(state = state)

    internal companion object {
        /** The number of seconds in one minute. */
        private const val SECONDS_PER_MINUTE = 60

        /** The number of tenths in one second. */
        private const val TENTHS_PER_SECOND = 10

        /** A timer at zero in the ready state. */
        val ZERO: TimerReading = TimerReading(0, 0, 0, TimerState.READY)
    }
}

/** One item of an event message. */
internal sealed interface EventItem {
    /** The current weight. */
    data class Weight(val reading: WeightReading) : EventItem

    /** The battery level as a percentage. */
    data class Battery(val percent: Int) : EventItem

    /** The current timer value. */
    data class Timer(val reading: TimerReading) : EventItem
}
