package co.acaia.sdk

import co.acaia.sdk.protocol.Command
import co.acaia.sdk.protocol.Frame
import co.acaia.sdk.protocol.ScaleModel
import co.acaia.sdk.session.SessionTiming
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.cancel
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.launch
import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.test.assertFailsWith

/** The lifecycle of a scale: disconnecting, losing the link, failing to connect, and the raw packets. */
class AcaiaScaleLifecycleTest {
    /** The link under test. */
    private val link = FakeLink()

    /** A discovered Onyx. */
    private val discovered = DiscoveredScale("00:11:22:33:44:55", "ACAIAM-O TEST", -40, ScaleModel.ONYX)

    /** Short time constants, with a liveness timeout that the tests do not reach by accident. */
    private val fast = SessionTiming(heartbeatInterval = 100, notificationRequestDelay = 20, livenessTimeout = 30_000)

    /** Creates a scale on the fake link that has not started. */
    private fun TestScope.makeScale(timing: SessionTiming = fast): AcaiaScale =
        AcaiaScale(discovered, link, timing, TestClock(testScheduler), EventIntervals.STANDARD, backgroundScope.coroutineContext)

    /** Creates a scale and completes the connection sequence. */
    private suspend fun TestScope.connectedScale(): AcaiaScale {
        val scale = makeScale()
        link.push(SampleFrames.event)
        scale.start()
        return scale
    }

    /** Disconnecting closes the link, completes the flows, and makes commands fail. */
    @Test
    fun `disconnect ends the session`() = runTest {
        val scale = connectedScale()
        val (states, job) = collectInto(scale.connectionStates)
        scale.disconnect()
        scale.disconnect()
        job.join()
        assertTrue(link.isClosed)
        assertEquals(listOf(ConnectionState.Connected, ConnectionState.Disconnected(DisconnectReason.REQUESTED)), states)
        assertFalse(scale.isConnected)
        assertFailsWith<AcaiaException.NotConnected> { scale.tare() }
        assertFailsWith<AcaiaException.NotConnected> { scale.requestStatus() }
        assertEquals(ConnectionState.Disconnected(DisconnectReason.REQUESTED), firstValue(scale.connectionStates))
    }

    /** A link that drops is reported as a lost connection. */
    @Test
    fun `a dropped link is reported`() = runTest {
        val scale = connectedScale()
        link.drop()
        val state = firstValue(scale.connectionStates) { it != ConnectionState.Connected }
        assertEquals(ConnectionState.Disconnected(DisconnectReason.CONNECTION_LOST), state)
        assertNotNull(firstValue(scale.weightUpdates))
    }

    /** A scale that never sends data makes the connection attempt fail. */
    @Test
    fun `start fails when the scale stays silent`() = runTest {
        val silent = SessionTiming(heartbeatInterval = 50, notificationRequestDelay = 10, livenessTimeout = 150)
        val scale = makeScale(silent)
        assertFailsWith<AcaiaException.ConnectionLost> { scale.start() }
        assertTrue(link.isClosed)
    }

    /** A failed write ends the connection. */
    @Test
    fun `a failed write ends the connection`() = runTest {
        val scale = connectedScale()
        link.failWrites()
        scale.tare()
        val state = firstValue(scale.connectionStates) { it != ConnectionState.Connected }
        assertEquals(ConnectionState.Disconnected(DisconnectReason.CONNECTION_LOST), state)
    }

    /** Cancelling the coroutine that is connecting ends the attempt. */
    @Test
    fun `cancelling start ends the attempt`() = runTest {
        val scale = makeScale()
        val attempt = async { scale.start() }
        assertTrue(eventually { link.writes.size >= 3 })
        attempt.cancel()
        assertFailsWith<CancellationException> { attempt.await() }
        assertTrue(eventually { link.isClosed })
        assertFalse(scale.isConnected)
    }

    /** A caller cancelled before the session begins still gets the link closed. */
    @Test
    fun `start in a cancelled coroutine closes the link`() = runTest {
        val scale = makeScale()
        val attempt = async {
            currentCoroutineContext().cancel()
            scale.start()
        }
        assertFailsWith<CancellationException> { attempt.await() }
        assertTrue(eventually { link.isClosed })
        assertTrue(link.writes.isEmpty())
        assertFalse(scale.isConnected)
    }

    /** Disconnecting from a coroutine that is being cancelled still ends the session. */
    @Test
    fun `disconnect in a cancelled coroutine ends the session`() = runTest {
        val scale = connectedScale()
        val user = launch {
            try {
                awaitCancellation()
            } finally {
                scale.disconnect()
            }
        }
        testScheduler.runCurrent()
        user.cancel()
        user.join()
        assertTrue(link.isClosed)
        assertFalse(scale.isConnected)
        assertEquals(ConnectionState.Disconnected(DisconnectReason.REQUESTED), firstValue(scale.connectionStates))
    }

    /** A link that fails while it is read ends the connection at once, without a crash. */
    @Test
    fun `a link that fails while it is read ends the connection`() = runTest {
        val scale = connectedScale()
        link.fail(IllegalStateException("the link broke"))
        val state = firstValue(scale.connectionStates) { it != ConnectionState.Connected }
        assertEquals(ConnectionState.Disconnected(DisconnectReason.CONNECTION_LOST), state)
        // Long before the liveness timeout, which would also end the connection.
        assertTrue(testScheduler.currentTime < fast.livenessTimeout)
        assertTrue(eventually { link.isClosed })
    }

    /** The raw packets show the connection sequence and the notifications, in order. */
    @Test
    fun `raw packets include the connection sequence and received data`() = runTest {
        val scale = connectedScale()
        link.push(SampleFrames.status)
        val request = Command.NOTIFICATION_REQUEST.frame.bytes
        assertNotNull(firstValue(scale.rawPackets) { it.direction == RawPacket.Direction.SENT && it.bytes.toList() == request.map(Int::toByte) })
        assertNotNull(firstValue(scale.rawPackets) { it.bytes.toList() == SampleFrames.status.map(Int::toByte) })
        scale.disconnect()

        val packets = scale.rawPackets.toList()
        val sent = packets.filter { it.direction == RawPacket.Direction.SENT }.map { it.bytes.toList() }
        val received = packets.filter { it.direction == RawPacket.Direction.RECEIVED }.map { it.bytes.toList() }
        val sequence = listOf(Command.Identify, Command.NOTIFICATION_REQUEST)
        assertEquals(sequence.map { command -> command.frame.bytes.map(Int::toByte) }, sent.take(2))
        assertEquals(listOf(SampleFrames.event, SampleFrames.status).map { it.map(Int::toByte) }, received)
        assertEquals(
            "EF DD 0B 30 31 32 33 34 35 36 37 38 39 30 31 32 33 34 9A 6D",
            packets.first { it.direction == RawPacket.Direction.SENT }.hexString,
        )
        assertEquals(packets.map { it.timestamp }.sorted(), packets.map { it.timestamp })
    }

    /** Disconnecting while the link is already going down still waits until the link is closed. */
    @Test
    fun `disconnect waits for a link that is already closing`() = runTest {
        val scale = connectedScale()
        link.drop()
        scale.disconnect()
        assertTrue(eventually { link.isClosed })
        assertFalse(scale.isConnected)
    }

    /** A rejected frame does not disturb the session. */
    @Test
    fun `a corrupted frame is skipped`() = runTest {
        val scale = connectedScale()
        link.push(SampleFrames.status.dropLast(1) + 0xFF)
        link.push(SampleFrames.status)
        assertEquals(100, firstValue(scale.batteryUpdates))
    }
}
