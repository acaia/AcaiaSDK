package co.acaia.sdk

import co.acaia.sdk.protocol.EventItem
import co.acaia.sdk.protocol.EventMessage
import co.acaia.sdk.protocol.TimerItemLength
import co.acaia.sdk.protocol.TimerReading
import co.acaia.sdk.protocol.TimerState
import co.acaia.sdk.protocol.WeightReading
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.math.BigDecimal

class EventMessageTest {
    /** The names the vectors use for timer states. */
    private val stateNames = mapOf(TimerState.READY to "ready", TimerState.RUNNING to "running", TimerState.STOPPED to "stopped")

    /** The names the vectors use for weight units. */
    private val unitNames = mapOf(WeightUnit.GRAMS to "g", WeightUnit.OUNCES to "oz")

    /** Checks one decoded item against its vector entry. */
    private fun assertMatch(case: String, item: EventItem, expected: JSONObject) {
        when (item) {
            is EventItem.Weight -> {
                val weight = item.reading
                assertEquals(case, "weight", expected.getString("kind"))
                assertEquals(case, expected.getLong("raw"), weight.rawValue)
                assertEquals(case, expected.getInt("decimals"), weight.decimalPlaces)
                assertEquals(case, expected.getBoolean("stable"), weight.isStable)
                assertEquals(case, expected.getBoolean("negative"), weight.isNegative)
                assertEquals(case, expected.getString("unit"), unitNames[weight.unit])
                assertEquals(case, 0, BigDecimal(expected.getString("value")).compareTo(weight.value))
            }
            is EventItem.Timer -> {
                val timer = item.reading
                assertEquals(case, "timer", expected.getString("kind"))
                assertEquals(case, expected.getInt("minutes"), timer.minutes)
                assertEquals(case, expected.getInt("seconds"), timer.seconds)
                assertEquals(case, expected.getInt("tenths"), timer.tenths)
                assertEquals(case, expected.stringOrNull("state"), timer.state?.let(stateNames::get))
            }
            is EventItem.Battery -> {
                assertEquals(case, "battery", expected.getString("kind"))
                assertEquals(case, expected.getInt("percent"), item.percent)
            }
        }
    }

    /** The vector file is present and not empty. */
    @Test
    fun `vector file is loaded`() {
        assertTrue(Vectors.load("events.json").size >= 18)
    }

    /** Every vector decodes to the expected items, in order. */
    @Test
    fun `matches the shared vectors`() {
        for (vector in Vectors.load("events.json")) {
            val name = vector.getString("name")
            val timerLength = checkNotNull(TimerItemLength.of(vector.getInt("timer_length")))
            val items = EventMessage.items(Vectors.bytes(vector.getString("payload")), timerLength)
            val expected = Vectors.objects(vector.getJSONArray("items"))
            assertEquals(name, expected.size, items.size)
            items.zip(expected).forEach { (item, entry) -> assertMatch(name, item, entry) }
        }
    }

    /** The elapsed time combines minutes, seconds, and tenths. */
    @Test
    fun `timer reading reports elapsed tenths`() {
        assertEquals(623, TimerReading(1, 2, 3, TimerState.RUNNING).elapsedTenths)
    }

    /** A state byte outside the documented values is reported as no state. */
    @Test
    fun `unknown timer state decodes as null`() {
        val items = EventMessage.items(listOf(0x06, 0x07, 0x00, 0x01, 0x02, 0x09), TimerItemLength.WITH_STATE)
        assertEquals(listOf(EventItem.Timer(TimerReading(0, 1, 2, null))), items)
    }

    /** An empty payload and a zero-weight negative flag do not crash or produce a negative zero. */
    @Test
    fun `degenerate payloads`() {
        assertTrue(EventMessage.items(emptyList(), TimerItemLength.WITH_STATE).isEmpty())
        val items = EventMessage.items(listOf(0x08, 0x05, 0x00, 0x00, 0x00, 0x00, 0x01, 0x02), TimerItemLength.WITH_STATE)
        val weight = (items.first() as EventItem.Weight).reading
        assertEquals(0, weight.value.signum())
    }

    /** A weight item with more decimal places than the protocol allows is dropped, not reported as zero. */
    @Test
    fun `weight with too many decimal places is dropped`() {
        for (decimalPlaces in listOf(6, 38, 128, 129, 255)) {
            val payload = listOf(0x08, 0x05, 0xE7, 0x03, 0x00, 0x00, decimalPlaces, 0x00)
            assertTrue("$decimalPlaces", EventMessage.items(payload, TimerItemLength.WITH_STATE).isEmpty())
        }
    }

    /** The largest value at the largest allowed number of decimal places is exact. */
    @Test
    fun `largest weight value is exact`() {
        val reading = WeightReading(0xFFFF_FFFFL, WeightReading.MAX_DECIMAL_PLACES, isStable = true, isNegative = true)
        assertEquals(BigDecimal("-42949.67295"), reading.value)
    }
}
