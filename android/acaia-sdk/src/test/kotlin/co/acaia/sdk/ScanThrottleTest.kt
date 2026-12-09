package co.acaia.sdk

import co.acaia.sdk.transport.ScanThrottle
import org.junit.Assert.assertEquals
import org.junit.Test

/** The limit on scan starts that Android applies. */
class ScanThrottleTest {
    private val throttle = ScanThrottle()

    /** Starts scans at the given times. */
    private fun startAt(vararg times: Long) = times.forEach { throttle.started(it) }

    @Test
    fun `five starts in the window need no wait`() {
        startAt(0, 1_000, 2_000, 3_000)
        assertEquals(0, throttle.delayBeforeStart(4_000))
    }

    @Test
    fun `a sixth start waits until the oldest leaves the window`() {
        startAt(0, 1_000, 2_000, 3_000, 4_000)
        assertEquals(25_000, throttle.delayBeforeStart(5_000))
        assertEquals(1, throttle.delayBeforeStart(29_999))
        assertEquals(0, throttle.delayBeforeStart(30_000))
    }

    @Test
    fun `starts that left the window no longer count`() {
        startAt(0, 1_000, 2_000, 3_000, 4_000)
        throttle.started(31_000)
        // 0 and 1_000 have left the window; 2_000 is now the oldest of five.
        assertEquals(0, throttle.delayBeforeStart(31_500))
        throttle.started(31_500)
        assertEquals(200, throttle.delayBeforeStart(31_800))
    }
}
