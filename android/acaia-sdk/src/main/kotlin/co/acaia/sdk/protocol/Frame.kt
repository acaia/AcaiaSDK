package co.acaia.sdk.protocol

/**
 * The message types of the Acaia Open Protocol.
 *
 * @property raw The message type byte.
 */
internal enum class MessageType(val raw: Int) {
    /** Heartbeat command, application to scale. */
    HEARTBEAT(0x00),

    /** Tare command, application to scale. */
    TARE(0x04),

    /** Status request command, application to scale. */
    STATUS_REQUEST(0x06),

    /** Status message, scale to application. */
    STATUS(0x08),

    /** Identify command, application to scale. */
    IDENTIFY(0x0B),

    /** Notification request (application to scale) and event message (scale to application). */
    EVENT(0x0C),

    /** Timer command (application to scale) and timer message (scale to application). */
    TIMER(0x0D),
    ;

    internal companion object {
        /** The message types an application receives whose payload begins with a length byte. */
        val received: Set<Int> = setOf(STATUS.raw, EVENT.raw)

        /**
         * The message types an application receives whose payload has a fixed length, with that
         * length in bytes.
         */
        val fixedPayloadLengths: Map<Int, Int> = mapOf(TIMER.raw to 2)

        /** The message type with a type byte, or `null` when the byte is not one of them. */
        fun of(raw: Int): MessageType? = entries.firstOrNull { it.raw == raw }
    }
}

/**
 * One protocol frame: header, message type, payload, and checksum.
 *
 * See section 3 of the Acaia Open Protocol.
 *
 * @property type The message type byte.
 * @property payload The payload bytes, without header, message type, or checksum.
 */
internal data class Frame(val type: Int, val payload: Bytes) {
    /** The complete frame as it is written to, or read from, the scale. */
    val bytes: Bytes get() = HEADER + listOf(type) + payload + Checksum.of(payload).bytes

    internal companion object {
        /** The two bytes that begin every frame. */
        val HEADER: Bytes = listOf(0xEF, 0xDD)

        /** The number of bytes before the payload: the header and the message type. */
        val PREFIX_LENGTH: Int = HEADER.size + 1

        /** The number of bytes in a frame besides the payload: header, message type, and checksum. */
        val OVERHEAD: Int = PREFIX_LENGTH + Checksum.BYTE_COUNT
    }
}
