package co.acaia.sdk.transport

import java.util.UUID

/**
 * One Bluetooth service a scale can offer, with the characteristics to use. See section 2.2 of
 * the Acaia Open Protocol.
 *
 * @property service The UUID of the service.
 * @property notify The characteristic the scale notifies on.
 * @property write The characteristic the application writes to. One service uses the same
 *   characteristic for both directions.
 */
internal data class ScaleService(val service: UUID, val notify: UUID, val write: UUID) {
    /** Whether one characteristic carries both directions. */
    val sharesCharacteristic: Boolean get() = notify == write

    internal companion object {
        /** Creates a service from UUID strings, each one of 16 or 128 bits. */
        fun of(service: String, notify: String, write: String): ScaleService =
            ScaleService(BluetoothProfile.uuid(service), BluetoothProfile.uuid(notify), BluetoothProfile.uuid(write))
    }
}

/** The Bluetooth identifiers and limits of the protocol. See section 2 of the Acaia Open Protocol. */
internal object BluetoothProfile {
    /** The prefix of a 128-bit UUID made from a 16-bit one, before the 16 bits. */
    private const val BASE_PREFIX = "0000"

    /** The rest of the Bluetooth base UUID, after the 16 bits. */
    private const val BASE_SUFFIX = "-0000-1000-8000-00805F9B34FB"

    /** The number of hexadecimal digits of a 16-bit UUID. */
    private const val SHORT_UUID_LENGTH = 4

    /** The services of the protocol, in the order of the table. A scale offers one of them. */
    val services: List<ScaleService> = listOf(
        ScaleService.of(service = "1820", notify = "2A80", write = "2A80"),
        ScaleService.of(
            service = "49535343-FE7D-4AE5-8FA9-9FAFD205E455",
            notify = "49535343-1E4D-4BD9-BA61-23C647249616",
            write = "49535343-8841-43F4-A8D4-ECBE34729BB3",
        ),
        ScaleService.of(
            service = "0000FE40-CC7A-482A-984A-7F2ED5B3E58F",
            notify = "0000FE42-8E22-4541-9D4C-21EDAE82ED19",
            write = "0000FE41-8E22-4541-9D4C-21EDAE82ED19",
        ),
    )

    /** The descriptor that turns notifications on, defined by the Bluetooth specification. */
    val clientCharacteristicConfiguration: UUID = uuid("2902")

    /**
     * The ATT MTU to ask the scale for: the largest that fits in one link-layer packet. The link
     * asks so that the MTU is exchanged, not for the size (section 2.3 of the Acaia Open Protocol).
     */
    const val MTU: Int = 247

    /**
     * The longest time to wait for a link to open, in milliseconds, including a second connection
     * attempt ([CONNECT_ATTEMPTS]).
     */
    const val CONNECT_TIMEOUT_MILLIS: Long = 10_000

    /**
     * How many times to try to make the connection while a link opens. Android often fails a
     * first attempt, typically with status 133, and the next attempt succeeds.
     */
    const val CONNECT_ATTEMPTS: Int = 2

    /** How long to wait after a failed connection attempt before the next one, in milliseconds. */
    const val CONNECT_RETRY_DELAY_MILLIS: Long = 500

    /**
     * The longest time one connection attempt may take until the connection is made, in
     * milliseconds. Android reports a connection that never comes up only after about 30 seconds,
     * so the link gives up on the attempt sooner and makes the next one. All attempts and the
     * waits between them fit in [CONNECT_TIMEOUT_MILLIS].
     *
     * Once the connection is made, only [CONNECT_TIMEOUT_MILLIS] limits the attempt. Android
     * discovers every attribute of the scale, not only those of the protocol, and on some models
     * that alone takes several seconds.
     */
    const val ATTEMPT_TIMEOUT_MILLIS: Long = 4_500

    /**
     * How long to wait after the connection is made before discovering the services, in
     * milliseconds. Some phones report no services when asked at once.
     */
    const val DISCOVERY_DELAY_MILLIS: Long = 600

    /**
     * The wait before discovering the services of a device the phone is bonded with, in
     * milliseconds. The phone encrypts the link first.
     */
    const val BONDED_DISCOVERY_DELAY_MILLIS: Long = 1_600

    /**
     * How long to wait after the connection is made before discovering the services.
     *
     * @param bonded Whether the phone is bonded with the device.
     */
    fun discoveryDelayMillis(bonded: Boolean): Long =
        if (bonded) BONDED_DISCOVERY_DELAY_MILLIS else DISCOVERY_DELAY_MILLIS

    /** The signal strength Android reports when it has no reading. */
    const val UNKNOWN_RSSI: Int = 127

    /**
     * Finds the service to use among the services a device offers.
     *
     * @param offered The UUIDs of the services the device offers.
     * @return The first service of the protocol that the device offers, or `null`.
     */
    fun service(offered: Collection<UUID>): ScaleService? = services.firstOrNull { it.service in offered }

    /**
     * Parses a UUID. A 16-bit UUID, such as `2A80`, becomes the 128-bit UUID of the Bluetooth base.
     *
     * @param string Four hexadecimal digits, or a 128-bit UUID in its usual form.
     */
    fun uuid(string: String): UUID = UUID.fromString(
        if (string.length == SHORT_UUID_LENGTH) "$BASE_PREFIX$string$BASE_SUFFIX" else string,
    )
}
