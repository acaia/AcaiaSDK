package co.acaia.sdk.transport

import co.acaia.sdk.protocol.Bytes
import kotlinx.coroutines.flow.Flow

/**
 * A device a transport found while scanning.
 *
 * @property id The identifier to pass to [ScaleTransport.connect].
 * @property name The advertised name.
 * @property rssi The signal strength in dBm, or `null` when it is not known.
 */
internal data class TransportDiscovery(val id: String, val name: String, val rssi: Int?)

/**
 * Finds scales and opens links to them.
 *
 * The SDK has two transports: Bluetooth, and a simulated one that needs no hardware.
 */
internal interface ScaleTransport {
    /**
     * Scans for devices.
     *
     * @return A flow of discoveries. Each collection runs its own scan until the collector stops.
     *   The flow fails with an [co.acaia.sdk.AcaiaException] when scanning is not possible.
     */
    fun scan(): Flow<TransportDiscovery>

    /**
     * Opens a link to a device that a scan reported.
     *
     * @param id The identifier from the discovery.
     * @return A link that is ready to carry frames in both directions.
     * @throws co.acaia.sdk.AcaiaException when the link cannot be opened.
     */
    suspend fun connect(id: String): ScaleLink
}

/** An open, two-way byte channel to one scale. */
internal interface ScaleLink {
    /**
     * The bytes the scale sends, one element per notification. Collect it once. The flow
     * completes when the link closes, whichever side closes it.
     */
    val incoming: Flow<Bytes>

    /**
     * Writes one command frame to the scale.
     *
     * @throws co.acaia.sdk.AcaiaException.NotConnected when the link is closed.
     */
    suspend fun write(bytes: Bytes)

    /** Closes the link. Closing a closed link does nothing. */
    suspend fun close()
}
