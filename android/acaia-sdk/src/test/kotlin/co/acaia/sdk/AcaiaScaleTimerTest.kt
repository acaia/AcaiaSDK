package co.acaia.sdk

import co.acaia.sdk.protocol.Bytes
import co.acaia.sdk.protocol.Command
import co.acaia.sdk.protocol.MessageType
import co.acaia.sdk.protocol.ScaleModel
import co.acaia.sdk.session.SessionTiming
import co.acaia.sdk.transport.ScaleLink
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.receiveAsFlow
import kotlinx.coroutines.test.TestCoroutineScheduler
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** A link that records each write with the virtual time at which it arrived. */
private class TimedLink(private val scheduler: TestCoroutineScheduler) : ScaleLink {
    private val channel = Channel<Bytes>(Channel.UNLIMITED)

    override val incoming: Flow<Bytes> = channel.receiveAsFlow()

    /** The writes received so far, with their times. */
    val writes = mutableListOf<Pair<Bytes, Long>>()

    /** Delivers bytes as one notification from the scale. */
    fun push(bytes: Bytes) {
        channel.trySend(bytes)
    }

    override suspend fun write(bytes: Bytes) {
        writes += bytes to scheduler.currentTime
    }

    override suspend fun close() {
        channel.close()
    }
}

/** The timer commands: the spacing the protocol asks for, and scales without a timer. */
class AcaiaScaleTimerTest {
    /** Short time constants, with a liveness timeout that the tests do not reach. */
    private val fast = SessionTiming(heartbeatInterval = 100, notificationRequestDelay = 20, livenessTimeout = 30_000)

    /** Connects a scale of the given model on a timed link. */
    private suspend fun TestScope.connectedScale(name: String, model: ScaleModel, link: TimedLink): AcaiaScale {
        val discovered = DiscoveredScale("00:11:22:33:44:55", name, -40, model)
        val scale = AcaiaScale(discovered, link, fast, TestClock(testScheduler), EventIntervals.STANDARD, backgroundScope.coroutineContext)
        link.push(SampleFrames.event)
        scale.start()
        return scale
    }

    /** The times at which the timer commands were written. */
    private fun TimedLink.timerTimes(): List<Long> = writes.filter { it.first[2] == MessageType.TIMER.raw }.map { it.second }

    /** Whether the link received a tare command. */
    private fun TimedLink.wroteTare(): Boolean = writes.any { it.first == Command.Tare.frame.bytes }

    @Test
    fun `timer commands are written at least 250 ms apart`() = runTest {
        val link = TimedLink(testScheduler)
        val scale = connectedScale("ACAIAM-O TEST", ScaleModel.ONYX, link)
        scale.stopTimer()
        scale.resetTimer()
        scale.startTimer()
        scale.tare()
        assertTrue(eventually { link.timerTimes().size == 3 && link.wroteTare() })
        link.timerTimes().zipWithNext().forEach { (earlier, later) ->
            assertTrue(later - earlier >= AcaiaScale.TIMER_COMMAND_SPACING)
        }
        scale.disconnect()
    }

    @Test
    fun `the spacing allows for a clock that counts whole milliseconds`() = runTest {
        val link = TimedLink(testScheduler)
        val scale = connectedScale("ACAIAM-O TEST", ScaleModel.ONYX, link)
        scale.stopTimer()
        scale.resetTimer()
        assertTrue(eventually { link.timerTimes().size == 2 })
        // Two times that the clock gives 250 ms apart can be almost a millisecond closer.
        val (earlier, later) = link.timerTimes()
        assertEquals(AcaiaScale.TIMER_COMMAND_SPACING + 1, later - earlier)
        scale.disconnect()
    }

    @Test
    fun `a scale without a timer receives no timer command`() = runTest {
        val link = TimedLink(testScheduler)
        val scale = connectedScale("UMBRA TEST", ScaleModel.UMBRA, link)
        assertFalse(scale.hasTimer)
        scale.startTimer()
        scale.stopTimer()
        scale.resetTimer()
        scale.tare()
        assertTrue(eventually { link.wroteTare() })
        assertTrue(link.timerTimes().isEmpty())
        scale.disconnect()
    }

    @Test
    fun `only Umbra and a scale treated as Umbra have no timer`() {
        ScaleModel.entries.forEach {
            assertEquals(it != ScaleModel.UMBRA && it != ScaleModel.OTHER, it.hasTimer)
        }
        assertFalse(requireNotNull(DiscoveredScale.of("1", "UMBRA 1")).hasTimer)
        // The name ACAIAS does not give the model, so the scale is treated as Umbra. ACAIAS-P is Pyxis2.
        assertFalse(requireNotNull(DiscoveredScale.of("3", "ACAIAS-1A2B")).hasTimer)
        assertTrue(requireNotNull(DiscoveredScale.of("4", "ACAIAS-P1A2B")).hasTimer)
        assertTrue(requireNotNull(DiscoveredScale.of("2", "PEARLS 1")).hasTimer)
    }
}
