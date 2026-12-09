package co.acaia.sdk.protocol

/**
 * A sequence of bytes, each one an `Int` from 0 to 255.
 *
 * The protocol code works on unsigned values, so that byte literals read as they do in the Acaia
 * Open Protocol and need no conversion.
 */
internal typealias Bytes = List<Int>

/** The mask that keeps the low eight bits of a value. */
internal const val BYTE_MASK: Int = 0xFF

/** Converts signed bytes, as Android delivers them, to unsigned [Bytes]. */
internal fun ByteArray.toBytes(): Bytes = map { it.toInt() and BYTE_MASK }

/** Converts unsigned [Bytes] to signed bytes, as Android writes them. */
internal fun Bytes.toByteArray(): ByteArray = ByteArray(size) { this[it].toByte() }

/**
 * The checksum of a frame payload, as defined in section 3 of the Acaia Open Protocol.
 *
 * The checksum covers the payload only, not the frame header or the message type.
 *
 * @property first The sum of the payload bytes at even indices, modulo 256.
 * @property second The sum of the payload bytes at odd indices, modulo 256.
 */
internal data class Checksum(val first: Int, val second: Int) {
    /** The two checksum bytes in the order they appear in a frame. */
    val bytes: Bytes get() = listOf(first, second)

    internal companion object {
        /** The number of checksum bytes at the end of a frame. */
        const val BYTE_COUNT: Int = 2

        /**
         * Computes the checksum of a payload.
         *
         * @param payload The payload bytes of a frame. An empty payload has the checksum `00 00`.
         */
        fun of(payload: Bytes): Checksum {
            var even = 0
            var odd = 0
            payload.forEachIndexed { index, byte ->
                if (index % 2 == 0) {
                    even = (even + byte) and BYTE_MASK
                } else {
                    odd = (odd + byte) and BYTE_MASK
                }
            }
            return Checksum(even, odd)
        }
    }
}
