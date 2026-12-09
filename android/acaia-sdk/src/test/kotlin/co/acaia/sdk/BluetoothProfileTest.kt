package co.acaia.sdk

import co.acaia.sdk.transport.BluetoothAccess
import co.acaia.sdk.transport.BluetoothProfile
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.UUID

class BluetoothProfileTest {
    /** A 16-bit UUID becomes the 128-bit UUID of the Bluetooth base. */
    @Test
    fun `short UUIDs are expanded`() {
        assertEquals(UUID.fromString("00001820-0000-1000-8000-00805f9b34fb"), BluetoothProfile.uuid("1820"))
        assertEquals(UUID.fromString("00002902-0000-1000-8000-00805f9b34fb"), BluetoothProfile.clientCharacteristicConfiguration)
    }

    /** Discovery waits longer for a bonded device. */
    @Test
    fun `discovery waits longer for a bonded device`() {
        assertEquals(600L, BluetoothProfile.discoveryDelayMillis(bonded = false))
        assertEquals(1_600L, BluetoothProfile.discoveryDelayMillis(bonded = true))
    }

    /** Every attempt, and the waits between them, fit in the connection timeout. */
    @Test
    fun `all attempts fit in the connection timeout`() {
        val attempts = BluetoothProfile.CONNECT_ATTEMPTS
        assertEquals(2, attempts)
        val total = attempts * BluetoothProfile.ATTEMPT_TIMEOUT_MILLIS +
            (attempts - 1) * BluetoothProfile.CONNECT_RETRY_DELAY_MILLIS
        assertTrue(total <= BluetoothProfile.CONNECT_TIMEOUT_MILLIS)
    }

    /**
     * After a connection that came up just before its attempt deadline, the wait and discovery
     * still have most of the connection timeout.
     */
    @Test
    fun `a late connection leaves time to discover the services`() {
        val remaining = BluetoothProfile.CONNECT_TIMEOUT_MILLIS - BluetoothProfile.ATTEMPT_TIMEOUT_MILLIS
        assertTrue(BluetoothProfile.BONDED_DISCOVERY_DELAY_MILLIS * 3 < remaining)
    }

    /** The services are the three of the protocol, in the order of its table. */
    @Test
    fun `services follow the protocol table`() {
        val services = BluetoothProfile.services
        assertEquals(
            listOf("00001820", "49535343", "0000fe40"),
            services.map { it.service.toString().substringBefore('-') },
        )
        assertTrue(services[0].sharesCharacteristic)
        assertEquals(BluetoothProfile.uuid("2A80"), services[0].notify)
        assertEquals(UUID.fromString("49535343-1E4D-4BD9-BA61-23C647249616"), services[1].notify)
        assertEquals(UUID.fromString("49535343-8841-43F4-A8D4-ECBE34729BB3"), services[1].write)
        assertEquals(UUID.fromString("0000FE42-8E22-4541-9D4C-21EDAE82ED19"), services[2].notify)
        assertEquals(UUID.fromString("0000FE41-8E22-4541-9D4C-21EDAE82ED19"), services[2].write)
    }

    /** The first service of the table that a device offers is used, and other devices are refused. */
    @Test
    fun `the first offered service of the table is chosen`() {
        val (first, second, third) = BluetoothProfile.services
        val unrelated = UUID.fromString("0000180F-0000-1000-8000-00805F9B34FB")
        assertEquals(first, BluetoothProfile.service(listOf(third.service, unrelated, first.service)))
        assertEquals(second, BluetoothProfile.service(listOf(unrelated, third.service, second.service)))
        assertEquals(third, BluetoothProfile.service(listOf(third.service)))
        assertNull(BluetoothProfile.service(listOf(unrelated)))
        assertNull(BluetoothProfile.service(emptyList()))
    }

    /** The limits of the transport match the Swift SDK. */
    @Test
    fun `limits match`() {
        assertEquals(10_000L, BluetoothProfile.CONNECT_TIMEOUT_MILLIS)
        assertEquals(127, BluetoothProfile.UNKNOWN_RSSI)
    }

    /** Android 12 and later need the scan and connect permissions, earlier versions the location. */
    @Test
    fun `required permissions depend on the Android version`() {
        assertEquals(
            listOf("android.permission.BLUETOOTH_SCAN", "android.permission.BLUETOOTH_CONNECT"),
            BluetoothAccess.requiredPermissions(31),
        )
        assertEquals(listOf("android.permission.ACCESS_FINE_LOCATION"), BluetoothAccess.requiredPermissions(30))
    }

    /** Before Android 12, a scan finds nothing while location services are off. */
    @Test
    fun `scans need location services before Android 12`() {
        assertTrue(BluetoothAccess.scanNeedsLocation(26))
        assertTrue(BluetoothAccess.scanNeedsLocation(30))
        assertFalse(BluetoothAccess.scanNeedsLocation(31))
    }
}
