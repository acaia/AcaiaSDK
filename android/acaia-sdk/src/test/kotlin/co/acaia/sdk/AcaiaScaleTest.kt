package co.acaia.sdk

import co.acaia.sdk.protocol.Bytes
import co.acaia.sdk.protocol.Command
import co.acaia.sdk.protocol.Frame
import co.acaia.sdk.protocol.MessageType
import co.acaia.sdk.protocol.ScaleModel
import co.acaia.sdk.protocol.TimerAction
import co.acaia.sdk.session.SessionTiming
import kotlinx.coroutines.async
import kotlinx.coroutines.delay
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.math.BigDecimal
import kotlin.test.assertFailsWith
import kotlin.time.Duration

class AcaiaScaleTest {
    /** The link under test. */
    private val link = FakeLink()

    /** A discovered Onyx. */
    private val discovered = DiscoveredScale("00:11:22:33:44:55", "ACAIAM-O TEST", -40, ScaleModel.ONYX)

    /** A discovered original Pearl. Its name begins with `PROCHBT`, so it gets the heartbeat. */
    private val originalPearl = DiscoveredScale("00:11:22:33:44:66", "PROCHBT001", -40, ScaleModel.PEARL_OR_LUNAR)

    /** Creates a scale on the fake link that has not started. It runs in the virtual time of the test. */
    private fun TestScope.makeScale(timing: SessionTiming = FAST, scale: DiscoveredScale = discovered): AcaiaScale =
        AcaiaScale(scale, link, timing, TestClock(testScheduler), EventIntervals.STANDARD, backgroundScope.coroutineContext)

    /** Creates a scale and completes the connection sequence. */
    private suspend fun TestScope.connectedScale(discoveredScale: DiscoveredScale = discovered): AcaiaScale {
        val scale = makeScale(scale = discoveredScale)
        link.push(SampleFrames.event)
        scale.start()
        return scale
    }

    /** The bytes of a command frame. */
    private fun bytes(command: Command): Bytes = command.frame.bytes

    /** A status message with only a battery level. */
    private fun status(percent: Int): Bytes = Frame(MessageType.STATUS.raw, listOf(0x02, percent)).bytes

    /** Starting sends the two commands of the connection sequence in order. */
    @Test
    fun `start runs the connection sequence`() = runTest {
        val scale = connectedScale()
        val sequence = listOf(bytes(Command.Identify), bytes(Command.NOTIFICATION_REQUEST))
        assertTrue(eventually { link.writes.take(2) == sequence })
        assertTrue(scale.isConnected)
        assertEquals(ConnectionState.Connected, firstValue(scale.connectionStates))
        assertEquals(discovered.id, scale.id)
        assertEquals("ACAIAM-O TEST", scale.name)
    }

    /** A scale can be started only once. */
    @Test
    fun `starting twice fails`() = runTest {
        val scale = connectedScale()
        assertFailsWith<AcaiaException.ConnectionFailed> { scale.start() }
    }

    /** The flows deliver the decoded weight, timer, and battery level. */
    @Test
    fun `flows deliver weight, timer, and battery`() = runTest {
        val scale = connectedScale()
        link.push(SampleFrames.status)
        val weight = firstValue(scale.weightUpdates)
        assertEquals(Weight(BigDecimal("2.6"), WeightUnit.GRAMS, 1, isStable = true), weight)
        assertEquals(2.6, weight?.doubleValue ?: 0.0, 0.0)
        assertEquals(ScaleTimer(Duration.ZERO, ScaleTimer.State.READY), firstValue(scale.timerUpdates))
        assertEquals(100, firstValue(scale.batteryUpdates))
    }

    /** The status flow delivers each status message. Onyx reports no unit. */
    @Test
    fun `status flow delivers the status`() = runTest {
        val scale = connectedScale()
        link.push(SampleFrames.status)
        assertEquals(ScaleStatus(100, null), firstValue(scale.statusUpdates))
    }

    /** A model that reports its unit in the status message delivers it. */
    @Test
    fun `status carries the unit on models that report it`() = runTest {
        val scale = makeScale(scale = DiscoveredScale("pearl-s", "PEARLS-1234", null, ScaleModel.PEARL_S))
        link.push(SampleFrames.event)
        scale.start()
        link.push(Frame(MessageType.STATUS.raw, listOf(0x03, 0x7F, 0x05)).bytes)
        assertEquals(ScaleStatus(100, WeightUnit.OUNCES), firstValue(scale.statusUpdates))
    }

    /** The status request is written to the scale. */
    @Test
    fun `status request is written to the scale`() = runTest {
        val scale = connectedScale()
        scale.requestStatus()
        assertTrue(eventually { link.writes.contains(bytes(Command.StatusRequest)) })
    }

    /** The battery level is delivered when it changes, and never above 100 %. */
    @Test
    fun `battery is delivered on change and capped at 100`() = runTest {
        val scale = connectedScale()
        val (levels, job) = collectInto(scale.batteryUpdates)
        listOf(80, 80, 79, 127, 100).forEach { link.push(status(it)) }
        assertEquals(100, firstValue(scale.batteryUpdates) { it == 100 })
        scale.disconnect()
        job.join()
        assertEquals(listOf(80, 79, 100), levels)
    }

    /** A battery item and a status message with the same level deliver it once. */
    @Test
    fun `battery is deduplicated across event and status messages`() = runTest {
        val scale = connectedScale()
        val (levels, job) = collectInto(scale.batteryUpdates)
        link.push(Frame(MessageType.EVENT.raw, listOf(0x03, 0x06, 0x50)).bytes)
        link.push(status(80))
        link.push(status(81))
        assertEquals(81, firstValue(scale.batteryUpdates) { it == 81 })
        scale.disconnect()
        job.join()
        assertEquals(listOf(80, 81), levels)
    }

    /** The command functions write the command frames. */
    @Test
    fun `commands are written to the scale`() = runTest {
        val scale = connectedScale()
        scale.tare()
        scale.startTimer()
        scale.stopTimer()
        scale.resetTimer()
        // Each timer command carries the next value of the counter. Tare does not.
        val expected = listOf(
            bytes(Command.Tare),
            bytes(Command.Timer(TimerAction.START, 0)),
            bytes(Command.Timer(TimerAction.STOP, 1)),
            bytes(Command.Timer(TimerAction.RESET, 2)),
        )
        assertTrue(eventually { link.writes.filter { it in expected } == expected })
    }

    /** The event intervals are written as a notification request with the intervals in it. */
    @Test
    fun `event intervals are written to the scale`() = runTest {
        val scale = connectedScale()
        scale.setEventIntervals(EventIntervals(weight = 0.1, timer = 0.2, battery = 20.0))
        assertTrue(eventually { link.writes.contains(INTERVALS_0_1_0_2_20) })
    }

    /** The original Pearl gets a heartbeat before identify, and then repeatedly. */
    @Test
    fun `heartbeat repeats on the original pearl`() = runTest {
        val scale = connectedScale(originalPearl)
        assertTrue(eventually { link.writes.firstOrNull() == bytes(Command.Heartbeat) })
        assertTrue(eventually { link.writes.count { it == bytes(Command.Heartbeat) } >= 3 })
        assertTrue(scale.isConnected)
    }

    /** Every other scale gets no heartbeat. */
    @Test
    fun `no heartbeat to other scales`() = runTest {
        val scale = connectedScale()
        delay(5 * FAST.heartbeatInterval)
        assertFalse(link.writes.contains(bytes(Command.Heartbeat)))
        assertTrue(scale.isConnected)
    }

    /** Commands fail while the connection sequence runs, as they do after it ended. */
    @Test
    fun `commands fail while connecting`() = runTest {
        val scale = makeScale()
        val attempt = async { scale.start() }
        assertTrue(eventually { link.writes.size >= 2 })
        assertFailsWith<AcaiaException.NotConnected> { scale.tare() }
        assertFalse(scale.isConnected)
        link.push(SampleFrames.event)
        attempt.await()
        assertTrue(scale.isConnected)
    }

    private companion object {
        /** Short time constants, with a liveness timeout that the tests do not reach by accident. */
        val FAST = SessionTiming(heartbeatInterval = 100, notificationRequestDelay = 20, livenessTimeout = 30_000)

        /** The notification request for the weight every 0.1 s, the timer every 0.2 s, and the battery every 20 s. */
        val INTERVALS_0_1_0_2_20: Bytes =
            listOf(0xEF, 0xDD, 0x0C, 0x09, 0x00, 0x01, 0x01, 0x02, 0x02, 0x02, 0x03, 0x04, 0x12, 0x06)
    }
}
