package co.acaia.sdk.protocol

/**
 * Finds frames in the stream of bytes a scale sends.
 *
 * A frame can span several notifications, and one notification can hold several frames, so the
 * assembler keeps the bytes that do not yet form a complete frame. It is a value: [feeding]
 * returns a new assembler and leaves the original unchanged.
 *
 * See section 3.2 of the Acaia Open Protocol.
 */
internal class FrameAssembler private constructor(
    /** Bytes received so far that do not yet form a complete frame. */
    private val buffer: Bytes,
) {
    /** Creates an assembler with an empty buffer. */
    constructor() : this(emptyList())

    /** Why a candidate frame was rejected. */
    enum class Failure {
        /** The checksum bytes do not match the payload. */
        CHECKSUM_MISMATCH,

        /** The length byte is zero. */
        INVALID_LENGTH,
    }

    /** One thing the assembler reports: a valid frame, or a rejected one. */
    sealed interface Output {
        /** A frame whose checksum is valid. */
        data class Valid(val frame: Frame) : Output

        /** A candidate frame that was rejected. */
        data class Rejected(val failure: Failure) : Output
    }

    /**
     * The result of [feeding].
     *
     * @property assembler The assembler to use for the next bytes.
     * @property outputs The frames and failures found, in order.
     */
    data class Step(val assembler: FrameAssembler, val outputs: List<Output>)

    /** The outcome of examining the buffered bytes once. */
    private sealed interface Examination {
        /** More bytes are needed. The bytes must be kept. */
        data class Wait(val kept: Bytes) : Examination

        /** Examination continues from the bytes, after reporting the output, if any. */
        data class Advance(val rest: Bytes, val output: Output?) : Examination
    }

    /** The number of bytes held while waiting for the rest of a frame. */
    val bufferedByteCount: Int get() = buffer.size

    /**
     * Adds received bytes and reports every frame they complete.
     *
     * @param bytes The value of one notification, or any other piece of the byte stream.
     * @return The assembler to use for the next bytes, and the frames and failures found.
     */
    fun feeding(bytes: Bytes): Step {
        var remaining = buffer + bytes
        val outputs = mutableListOf<Output>()
        while (true) {
            when (val step = examine(remaining)) {
                is Examination.Wait -> return Step(FrameAssembler(step.kept), outputs)
                is Examination.Advance -> {
                    remaining = step.rest
                    step.output?.let(outputs::add)
                }
            }
        }
    }

    private companion object {
        /** Examines the buffered bytes once, following the steps of section 3.2. */
        fun examine(bytes: Bytes): Examination {
            val start = headerIndex(bytes)
                // Keep a final header byte: the second one can arrive in the next notification.
                ?: return Examination.Wait(if (bytes.lastOrNull() == Frame.HEADER[0]) bytes.takeLast(1) else emptyList())
            val candidate = bytes.subList(start, bytes.size)
            val afterHeader = candidate.drop(Frame.HEADER.size)
            val type = afterHeader.firstOrNull() ?: return Examination.Wait(candidate)
            val length = MessageType.fixedPayloadLengths[type] ?: run {
                if (type !in MessageType.received) {
                    return Examination.Advance(afterHeader, null)
                }
                val lengthByte = afterHeader.getOrNull(1) ?: return Examination.Wait(candidate)
                if (lengthByte == 0) {
                    return Examination.Advance(afterHeader, Output.Rejected(Failure.INVALID_LENGTH))
                }
                lengthByte
            }
            val total = Frame.OVERHEAD + length
            if (candidate.size < total) {
                return Examination.Wait(candidate)
            }
            val payload = candidate.subList(Frame.PREFIX_LENGTH, Frame.PREFIX_LENGTH + length).toList()
            val checksum = candidate.subList(Frame.PREFIX_LENGTH + length, total)
            if (Checksum.of(payload).bytes != checksum) {
                return Examination.Advance(afterHeader, Output.Rejected(Failure.CHECKSUM_MISMATCH))
            }
            return Examination.Advance(candidate.drop(total), Output.Valid(Frame(type, payload)))
        }

        /** The index of the first frame header in [bytes], if it contains one. */
        fun headerIndex(bytes: Bytes): Int? =
            (0 until bytes.size - 1).firstOrNull { bytes[it] == Frame.HEADER[0] && bytes[it + 1] == Frame.HEADER[1] }
    }

    override fun equals(other: Any?): Boolean = other is FrameAssembler && other.buffer == buffer

    override fun hashCode(): Int = buffer.hashCode()
}
