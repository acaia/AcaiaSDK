package co.acaia.sdk

import co.acaia.sdk.protocol.StatusMessage
import co.acaia.sdk.protocol.StatusReading
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class StatusMessageTest {
    /** The vector file is present and not empty. */
    @Test
    fun `vector file is loaded`() {
        assertTrue(Vectors.load("status.json").size >= 3)
    }

    /** Every vector yields the expected battery percentage. */
    @Test
    fun `matches the shared vectors`() {
        for (vector in Vectors.load("status.json")) {
            val payload = Vectors.bytes(vector.getString("payload"))
            assertEquals(vector.getString("name"), vector.intOrNull("battery"), StatusMessage.batteryPercent(payload))
        }
    }

    /** Every vector that gives the position of the unit yields the expected unit, or none. */
    @Test
    fun `unit matches the shared vectors`() {
        for (vector in Vectors.load("status.json")) {
            val offset = vector.intOrNull("unit_offset") ?: continue
            val unit = StatusMessage.unit(Vectors.bytes(vector.getString("payload")), offset)
            val name = unit?.let { if (it == WeightUnit.OUNCES) "oz" else "g" }
            assertEquals(vector.getString("name"), vector.stringOrNull("unit"), name)
        }
    }

    /** A reading holds the battery level and the unit at the position of the model. */
    @Test
    fun `reading holds the battery level and the unit`() {
        val payload = listOf(0x05, 0x5A, 0x05, 0x01, 0x02)
        assertEquals(StatusReading(90, WeightUnit.OUNCES), StatusMessage.reading(payload, unitIndex = 2))
        assertEquals(StatusReading(90, WeightUnit.GRAMS), StatusMessage.reading(payload, unitIndex = 4))
        assertEquals(StatusReading(90, null), StatusMessage.reading(payload, unitIndex = null))
    }

    /** A payload without a battery byte gives no reading. */
    @Test
    fun `payload without a battery byte gives no reading`() {
        assertNull(StatusMessage.reading(listOf(0x01), unitIndex = 2))
    }

    /** An empty payload has no battery level. */
    @Test
    fun `empty payload has no battery level`() {
        assertNull(StatusMessage.batteryPercent(emptyList()))
    }

    /** A payload that ends before the unit byte has no unit. */
    @Test
    fun `short payload has no unit`() {
        assertNull(StatusMessage.unit(listOf(0x02, 0x5A), index = 2))
    }
}
