package co.acaia.sdk

import co.acaia.sdk.protocol.Checksum
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class ChecksumTest {
    /** The vector file is present and not empty, so the vector test cannot pass by running no cases. */
    @Test
    fun `vector file is loaded`() {
        assertTrue(Vectors.load("checksum.json").size >= 10)
    }

    /** Every vector produces the expected checksum bytes. */
    @Test
    fun `matches the shared vectors`() {
        for (vector in Vectors.load("checksum.json")) {
            val payload = Vectors.bytes(vector.getString("payload"))
            val expected = Vectors.bytes(vector.getString("checksum"))
            assertEquals(vector.getString("name"), expected, Checksum.of(payload).bytes)
        }
    }
}
