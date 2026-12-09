package co.acaia.sdk

import co.acaia.sdk.protocol.Command
import co.acaia.sdk.protocol.TimerAction
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class CommandTest {
    /** The command each vector name refers to. */
    private val commands: Map<String, Command> = mapOf(
        "heartbeat" to Command.Heartbeat,
        "identify" to Command.Identify,
        "notification_request" to Command.NOTIFICATION_REQUEST,
        "notification_request_weight_0_5_s" to Command.Intervals(weight = 5, battery = 2, timer = 5),
        "notification_request_timer_0_2_s" to Command.Intervals(weight = 1, battery = 2, timer = 2),
        "notification_request_battery_60_s" to Command.Intervals(weight = 1, battery = 6, timer = 5),
        "tare" to Command.Tare,
        "timer_start" to Command.Timer(TimerAction.START),
        "timer_reset" to Command.Timer(TimerAction.RESET),
        "timer_stop" to Command.Timer(TimerAction.STOP),
        "timer_stop_counter_05" to Command.Timer(TimerAction.STOP, counter = 0x05),
        "timer_reset_counter_06" to Command.Timer(TimerAction.RESET, counter = 0x06),
        "timer_start_counter_ff" to Command.Timer(TimerAction.START, counter = 0xFF),
        "status_request" to Command.StatusRequest,
    )

    /** The vector file names every command the SDK can send, and nothing else. */
    @Test
    fun `vector file covers every command`() {
        assertEquals(commands.keys, Vectors.load("commands.json").map { it.getString("name") }.toSet())
    }

    /** Every command encodes to the type, payload, and frame bytes in its vector. */
    @Test
    fun `encodes to the shared vectors`() {
        for (vector in Vectors.load("commands.json")) {
            val name = vector.getString("name")
            val frame = checkNotNull(commands[name]).frame
            assertEquals(name, Vectors.bytes(vector.getString("type")), listOf(frame.type))
            assertEquals(name, Vectors.bytes(vector.getString("payload")), frame.payload)
            assertEquals(name, Vectors.bytes(vector.getString("frame")), frame.bytes)
        }
    }

    /** The standard intervals give the notification request of the connection sequence. */
    @Test
    fun `standard intervals equal the notification request`() {
        assertEquals(Command.NOTIFICATION_REQUEST.frame, Command.eventIntervals(EventIntervals.STANDARD).frame)
    }

    /**
     * Seconds become the units of the protocol: tenths of a second for the weight and the timer,
     * tens of seconds for the battery.
     */
    @Test
    fun `intervals in seconds become protocol units`() {
        val intervals = EventIntervals(weight = 0.1, timer = 0.2, battery = 20.0)
        assertEquals(Command.Intervals(weight = 1, battery = 2, timer = 2), Command.eventIntervals(intervals))
        val slow = EventIntervals(weight = 0.5, timer = 1.0, battery = 60.0)
        assertEquals(Command.Intervals(weight = 5, battery = 6, timer = 10), Command.eventIntervals(slow))
    }

    /** An interval is rounded to its unit and kept between 1 and 255 units. */
    @Test
    fun `an interval is rounded and kept in range`() {
        val cases = listOf(
            Triple(0.1, 0.1, 1), Triple(0.5, 0.1, 5), Triple(0.26, 0.1, 3), Triple(0.2, 0.1, 2),
            Triple(25.5, 0.1, 255), Triple(0.0, 0.1, 1), Triple(-3.0, 0.1, 1), Triple(0.04, 0.1, 1),
            Triple(100.0, 0.1, 255), Triple(Double.NaN, 0.1, 1), Triple(Double.POSITIVE_INFINITY, 0.1, 255),
            Triple(20.0, 10.0, 2), Triple(4.0, 10.0, 1), Triple(2_550.0, 10.0, 255), Triple(9_999.0, 10.0, 255),
            // Halves round away from zero.
            Triple(25.0, 10.0, 3),
        )
        for ((seconds, unit, byte) in cases) {
            assertEquals("$seconds s in units of $unit s", byte, Command.intervalByte(seconds, unit))
        }
    }

    /** No command is longer than one write at the default ATT MTU. */
    @Test
    fun `every command fits in 20 bytes`() {
        commands.values.forEach { assertTrue(it.toString(), it.frame.bytes.size <= 20) }
    }
}
