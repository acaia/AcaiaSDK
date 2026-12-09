@file:OptIn(ExperimentalCoroutinesApi::class)

package co.acaia.sdk

import co.acaia.sdk.protocol.Command
import co.acaia.sdk.protocol.ScaleModel
import co.acaia.sdk.session.SessionTiming
import co.acaia.sdk.simulator.SimulatedTransport
import co.acaia.sdk.transport.TransportDiscovery
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.test.assertFailsWith
import kotlin.time.Duration

class AcaiaCentralTest {
    /** A central on a transport that runs its scales in the virtual time of the test. */
    private fun TestScope.central(transport: FakeTransport): AcaiaCentral =
        AcaiaCentral(transport, FAST, TestClock(testScheduler)) { backgroundScope.coroutineContext }

    /** A scan reports supported scales and leaves out other devices. */
    @Test
    fun `scan reports only supported scales`() = runTest {
        val onyx = TransportDiscovery("onyx", "acaiam-o1234", -60)
        val other = TransportDiscovery("other", "Headphones", -30)
        val found = central(FakeTransport(listOf(other, onyx), FakeLink())).scan().toList()
        assertEquals(listOf(onyx.id), found.map { it.id })
        assertEquals("acaiam-o1234", found.first().name)
        assertEquals(-60, found.first().rssi)
    }

    /** A scan reports every model of section 7 of the protocol. */
    @Test
    fun `scan reports every supported model`() = runTest {
        val expected = listOf(
            "ACAIAM-O1234" to ScaleModel.ONYX, "PEARLS-1234" to ScaleModel.PEARL_S, "PEARL-1234" to ScaleModel.PEARL,
            "LUNAR-1234" to ScaleModel.LUNAR, "PYXIS-1234" to ScaleModel.PYXIS, "CINCO-1234" to ScaleModel.CINCO,
            "ACAIAS-P1234" to ScaleModel.PYXIS_2, "UMBRA-1234" to ScaleModel.UMBRA, "COSMO-1234" to ScaleModel.COSMO,
            "PROCHBT001" to ScaleModel.PEARL_OR_LUNAR, "ACAIAS-1234" to ScaleModel.OTHER,
        )
        val discoveries = expected.mapIndexed { index, (name, _) -> TransportDiscovery("$index", name, null) }
        val found = central(FakeTransport(discoveries, FakeLink())).scan().toList()
        assertEquals(expected.map { it.first }, found.map { it.name })
        assertEquals(expected.map { it.second }, found.map { it.model })
    }

    /** A scan that cannot run ends with the transport's error. */
    @Test
    fun `scan passes on the transport's error`() = runTest {
        val error = AcaiaException.BluetoothUnavailable(AcaiaException.BluetoothIssue.POWERED_OFF)
        val central = central(FakeTransport(emptyList(), FakeLink(), scanError = error))
        val thrown = assertFailsWith<AcaiaException.BluetoothUnavailable> { central.scan().toList() }
        assertEquals(error, thrown)
    }

    /** A scan ends when the collector takes what it needs, and when its coroutine is cancelled. */
    @Test
    fun `a scan ends when its collector stops`() = runTest {
        val onyx = TransportDiscovery("onyx", "ACAIAM-O1234", null)
        val transport = FakeTransport(listOf(onyx), FakeLink(), staysOpen = true)
        val central = central(transport)

        assertEquals(onyx.id, central.scan().first().id)
        assertEquals(1, transport.endedScanCount.get())

        // A flow that is never collected starts no scan.
        central.scan()
        assertEquals(1, transport.endedScanCount.get())

        val reader = launch { central.scan().collect {} }
        runCurrent()
        reader.cancel()
        reader.join()
        assertEquals(2, transport.endedScanCount.get())
    }

    /** A value built for previews carries the model of its name, and other names are refused. */
    @Test
    fun `a discovered scale can be built from a supported name`() {
        val scale = DiscoveredScale.of("preview", "ACAIAM-O PREVIEW", rssi = -55)
        assertEquals("preview", scale?.id)
        assertEquals(-55, scale?.rssi)
        assertEquals(ScaleModel.ONYX, scale?.model)
        assertNull(DiscoveredScale.of("preview", "Headphones"))
    }

    /** Connecting with intervals sends them in the connection sequence, and the standard request is not sent. */
    @Test
    fun `connecting with intervals asks for them`() = runTest {
        val link = FakeLink()
        link.push(SampleFrames.event)
        val onyx = TransportDiscovery("onyx", "ACAIAM-O1234", null)
        val central = central(FakeTransport(listOf(onyx), link))
        val found = central.scan().first()
        val scale = central.connect(found, EventIntervals(weight = 0.1, timer = 0.2, battery = 20.0))
        val expected = listOf(0xEF, 0xDD, 0x0C, 0x09, 0x00, 0x01, 0x01, 0x02, 0x02, 0x02, 0x03, 0x04, 0x12, 0x06)
        assertTrue(eventually { link.writes.contains(expected) })
        assertFalse(link.writes.contains(Command.NOTIFICATION_REQUEST.frame.bytes))
        scale.disconnect()
    }

    /** Connecting to a scale the transport does not know fails. */
    @Test
    fun `connecting to an unknown scale fails`() = runTest {
        val central = central(FakeTransport(emptyList(), FakeLink()))
        val unknown = DiscoveredScale("unknown", "ACAIAM-O", null, ScaleModel.ONYX)
        assertFailsWith<AcaiaException.ScaleNotFound> { central.connect(unknown) }
    }

    /** The simulated central works end to end: scan, connect, read, command, disconnect. */
    @Test
    fun `simulated scale works end to end`() = runTest {
        val clock = TestClock(testScheduler)
        val transport = SimulatedTransport(clock) { backgroundScope.coroutineContext }
        val central = AcaiaCentral(transport, SessionTiming.STANDARD, clock) { backgroundScope.coroutineContext }
        val discovered = central.scan().first()
        assertEquals(SimulatedTransport.SCALE_NAME, discovered.name)
        assertEquals(-50, discovered.rssi)

        val scale = central.connect(discovered)
        assertEquals(WeightUnit.GRAMS, firstValue(scale.weightUpdates)?.unit)
        assertEquals(87, firstValue(scale.batteryUpdates))
        assertEquals(ScaleTimer.State.READY, firstValue(scale.timerUpdates)?.state)

        scale.startTimer()
        assertNotNull(firstValue(scale.timerUpdates) { it.state == ScaleTimer.State.RUNNING && it.elapsed > Duration.ZERO })

        scale.disconnect()
        assertEquals(ConnectionState.Disconnected(DisconnectReason.REQUESTED), firstValue(scale.connectionStates))
    }

    /** The simulated central refuses a scale it did not report. */
    @Test
    fun `the simulated central refuses an unknown scale`() = runTest {
        val unknown = checkNotNull(DiscoveredScale.of("unknown", SimulatedTransport.SCALE_NAME))
        assertFailsWith<AcaiaException.ScaleNotFound> { AcaiaCentral.simulated().connect(unknown) }
    }

    /** Every error has the same description as in the Swift SDK. */
    @Test
    fun `errors have descriptions`() {
        val expected = mapOf(
            AcaiaException.BluetoothUnavailable(AcaiaException.BluetoothIssue.POWERED_OFF) to "Bluetooth is switched off.",
            AcaiaException.BluetoothUnavailable(AcaiaException.BluetoothIssue.UNAUTHORIZED) to
                "This app is not allowed to use Bluetooth.",
            AcaiaException.BluetoothUnavailable(AcaiaException.BluetoothIssue.UNSUPPORTED) to
                "This device does not support Bluetooth Low Energy.",
            AcaiaException.BluetoothUnavailable(AcaiaException.BluetoothIssue.LOCATION_OFF) to
                "Location services are switched off. Scanning needs them on this device.",
            AcaiaException.ScaleNotFound() to "The scale was not found. Scan again.",
            AcaiaException.ConnectionFailed() to "The connection could not be established.",
            AcaiaException.ConnectionTimedOut() to "The scale did not respond in time.",
            AcaiaException.ServiceNotFound() to "The device is not a supported scale.",
            AcaiaException.ConnectionLost() to "The connection to the scale was lost.",
            AcaiaException.NotConnected() to "The scale is not connected.",
        )
        expected.forEach { (error, message) -> assertEquals(message, error.message) }
        assertEquals(10, expected.size)
    }

    /** Errors of the same kind are equal, and errors of different kinds are not. */
    @Test
    fun `errors compare by kind`() {
        assertEquals(AcaiaException.NotConnected(), AcaiaException.NotConnected())
        assertFalse(AcaiaException.NotConnected() == AcaiaException.ConnectionLost())
        assertFalse(
            AcaiaException.BluetoothUnavailable(AcaiaException.BluetoothIssue.POWERED_OFF) ==
                AcaiaException.BluetoothUnavailable(AcaiaException.BluetoothIssue.UNAUTHORIZED),
        )
    }

    private companion object {
        /** Short time constants, with a liveness timeout that the tests do not reach by accident. */
        val FAST = SessionTiming(heartbeatInterval = 100, notificationRequestDelay = 20, livenessTimeout = 30_000)
    }
}
