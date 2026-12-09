package co.acaia.sdk

import co.acaia.sdk.protocol.Frame
import co.acaia.sdk.protocol.FrameAssembler
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class FrameAssemblerTest {
    /** Feeds chunks to a new assembler and collects everything it reports. */
    private fun outputs(chunks: List<List<Int>>): List<FrameAssembler.Output> {
        var assembler = FrameAssembler()
        val outputs = mutableListOf<FrameAssembler.Output>()
        for (chunk in chunks) {
            val step = assembler.feeding(chunk)
            assembler = step.assembler
            outputs += step.outputs
        }
        return outputs
    }

    /** The assembler output one entry of `results` describes: a frame or an error. */
    private fun output(result: JSONObject): FrameAssembler.Output = when (val error = result.stringOrNull("error")) {
        "checksum" -> FrameAssembler.Output.Rejected(FrameAssembler.Failure.CHECKSUM_MISMATCH)
        "length" -> FrameAssembler.Output.Rejected(FrameAssembler.Failure.INVALID_LENGTH)
        null -> FrameAssembler.Output.Valid(
            Frame(Vectors.bytes(result.getString("type")).single(), Vectors.bytes(result.optString("payload"))),
        )
        else -> error("unknown error name: $error")
    }

    /** The chunks and expected outputs of every vector, by name. */
    private fun cases(): List<Triple<String, List<List<Int>>, List<FrameAssembler.Output>>> =
        Vectors.load("frames.json").map { vector ->
            Triple(
                vector.getString("name"),
                Vectors.strings(vector.getJSONArray("chunks")).map(Vectors::bytes),
                Vectors.objects(vector.getJSONArray("results")).map(::output),
            )
        }

    /** The vector file is present and not empty. */
    @Test
    fun `vector file is loaded`() {
        assertTrue(Vectors.load("frames.json").size >= 13)
    }

    /** Every vector produces the expected frames and errors, in order. */
    @Test
    fun `matches the shared vectors`() {
        for ((name, chunks, expected) in cases()) {
            assertEquals(name, expected, outputs(chunks))
        }
    }

    /** The same bytes produce the same result however they are split into chunks. */
    @Test
    fun `chunk boundaries do not change the result`() {
        for ((name, chunks, expected) in cases()) {
            val stream = chunks.flatten()
            assertEquals(name, expected, outputs(listOf(stream)))
            assertEquals(name, expected, outputs(stream.map { listOf(it) }))
        }
    }

    /** Feeding returns a new assembler and leaves the original unchanged. */
    @Test
    fun `feeding does not change the original assembler`() {
        val empty = FrameAssembler()
        val partial = empty.feeding(listOf(0xEF, 0xDD, 0x0C, 0x01)).assembler
        assertTrue(empty.feeding(listOf(0x01, 0x00)).outputs.isEmpty())
        assertEquals(
            listOf(FrameAssembler.Output.Valid(Frame(0x0C, listOf(0x01)))),
            partial.feeding(listOf(0x01, 0x00)).outputs,
        )
    }

    /** Bytes that never form a frame do not accumulate without bound. */
    @Test
    fun `buffer stays bounded on noise`() {
        assertEquals(0, FrameAssembler().feeding(List(10_000) { 0x55 }).assembler.bufferedByteCount)
    }

    /** A header followed by the largest length byte makes the assembler wait, but never for more than one frame. */
    @Test
    fun `buffer stays bounded while waiting for a frame`() {
        val largestFrame = Frame.OVERHEAD + 255
        val stream = listOf(0xEF, 0xDD, 0x0C, 0xFF) + List(10_000) { 0x55 }
        var assembler = FrameAssembler()
        var largest = 0
        for (byte in stream) {
            assembler = assembler.feeding(listOf(byte)).assembler
            largest = maxOf(largest, assembler.bufferedByteCount)
        }
        assertTrue(largest < largestFrame)
        assertEquals(0, assembler.bufferedByteCount)
    }
}
