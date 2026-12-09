package co.acaia.sdk.protocol

import co.acaia.sdk.WeightUnit

/**
 * What a status message reports.
 *
 * @property batteryPercent The battery level as a percentage.
 * @property unit The unit the scale is set to, or `null` when the model does not report it or the
 *   payload is too short to contain it.
 */
internal data class StatusReading(val batteryPercent: Int, val unit: WeightUnit?)

/**
 * Decodes status messages (message type `08`). See section 6.5 of the Acaia Open Protocol.
 *
 * The battery level is read on every model. The unit is read at the position section 7 gives for
 * the model. Every other byte of the message is reserved.
 */
internal object StatusMessage {
    /** The index of the byte that holds the battery level. */
    private const val BATTERY_INDEX = 1

    /** The bits of that byte that hold the battery level. Bit 7 is reserved. */
    private const val BATTERY_MASK = 0x7F

    /** The bits of the unit byte that hold the unit. Bit 7 is reserved. */
    private const val UNIT_MASK = 0x7F

    /** The unit values that mean ounces. Every other value means grams. */
    private val OUNCE_VALUES = setOf(1, 5)

    /**
     * Encodes the shortest status payload that carries a battery level.
     *
     * The SDK never sends this payload to a scale. The simulated scale uses it to produce the
     * messages a real scale sends.
     *
     * @param batteryPercent The battery level. Only bits 0 to 6 are kept.
     * @return The length byte followed by the battery byte.
     */
    fun payload(batteryPercent: Int): Bytes = listOf(BATTERY_INDEX + 1, batteryPercent and BATTERY_MASK)

    /**
     * Reads the battery level from a status message.
     *
     * @param payload The payload of the message, beginning with its length byte.
     * @return The battery level as a percentage, or `null` if the payload is too short to contain it.
     */
    fun batteryPercent(payload: Bytes): Int? = payload.getOrNull(BATTERY_INDEX)?.let { it and BATTERY_MASK }

    /**
     * Reads the unit from a status message.
     *
     * @param payload The payload of the message, beginning with its length byte.
     * @param index The index of the unit byte for the model in use.
     * @return The unit, or `null` if the payload is too short to contain it.
     */
    fun unit(payload: Bytes, index: Int): WeightUnit? = payload.getOrNull(index)?.let {
        if ((it and UNIT_MASK) in OUNCE_VALUES) WeightUnit.OUNCES else WeightUnit.GRAMS
    }

    /**
     * Reads everything this SDK uses from a status message.
     *
     * @param payload The payload of the message, beginning with its length byte.
     * @param unitIndex The index of the unit byte for the model in use, or `null` when the model
     *   does not report the unit.
     * @return The reading, or `null` if the payload is too short to contain the battery level.
     */
    fun reading(payload: Bytes, unitIndex: Int?): StatusReading? {
        val battery = batteryPercent(payload) ?: return null
        return StatusReading(battery, unitIndex?.let { unit(payload, it) })
    }
}
