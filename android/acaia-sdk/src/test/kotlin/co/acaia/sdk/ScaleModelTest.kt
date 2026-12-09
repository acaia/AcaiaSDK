package co.acaia.sdk

import co.acaia.sdk.protocol.ScaleModel
import co.acaia.sdk.protocol.TimerItemLength
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class ScaleModelTest {
    /** The vector file is present and not empty. */
    @Test
    fun `vector file is loaded`() {
        assertTrue(Vectors.load("models.json").size >= 9)
    }

    /** Every advertised name identifies the expected model, or none. */
    @Test
    fun `matches the shared vectors`() {
        for (vector in Vectors.load("models.json")) {
            val name = vector.getString("name")
            assertEquals("\"$name\"", vector.stringOrNull("model"), ScaleModel.fromAdvertisedName(name)?.id)
        }
    }

    /** Only names that begin with `PROCHBT` call for the heartbeat. */
    @Test
    fun `heartbeat matches the shared vectors`() {
        for (vector in Vectors.load("models.json")) {
            val name = vector.getString("name")
            assertEquals("\"$name\"", vector.getBoolean("heartbeat"), ScaleModel.needsHeartbeat(name))
        }
    }

    /** Only a scale with a timer gets timer commands. A name that identifies no scale gets none. */
    @Test
    fun `timer matches the shared vectors`() {
        for (vector in Vectors.load("models.json")) {
            val name = vector.getString("name")
            val hasTimer = ScaleModel.fromAdvertisedName(name)?.hasTimer ?: false
            assertEquals("\"$name\"", vector.getBoolean("timer"), hasTimer)
        }
    }

    /** Onyx sends a timer item with a state byte. */
    @Test
    fun `onyx timer item has a state byte`() {
        assertEquals(TimerItemLength.WITH_STATE, ScaleModel.ONYX.timerItemLength)
    }

    /** Every model other than Onyx sends a timer item without a state byte. */
    @Test
    fun `timer item has no state byte on other models`() {
        ScaleModel.entries.filter { it != ScaleModel.ONYX }.forEach {
            assertEquals(it.name, TimerItemLength.WITHOUT_STATE, it.timerItemLength)
        }
    }

    /** The table holds exactly the models of section 7. */
    @Test
    fun `supports the models of the protocol`() {
        val expected = setOf(
            "cinco", "cosmo", "lunar", "onyx", "other", "pearl", "pearl_or_lunar", "pearl_s", "pyxis", "pyxis_2", "umbra",
        )
        assertEquals(expected, ScaleModel.entries.map { it.id }.toSet())
    }

    /** Only Cinco and Pyxis take the decimal places of a weight from the status message. */
    @Test
    fun `cinco and pyxis read the decimal places from the status message`() {
        assertEquals(listOf(ScaleModel.CINCO, ScaleModel.PYXIS), ScaleModel.entries.filter { it.readsDecimalPlacesFromStatus })
    }

    /** Only Pyxis2 sends timer messages. */
    @Test
    fun `only pyxis2 sends timer messages`() {
        assertEquals(listOf(ScaleModel.PYXIS_2), ScaleModel.entries.filter { it.sendsTimerMessages })
    }

    /** The status message holds the unit at byte 2, at byte 4, or not at all, by model. */
    @Test
    fun `position of the unit in the status message`() {
        val atByteFour = setOf(ScaleModel.COSMO, ScaleModel.OTHER, ScaleModel.PYXIS_2, ScaleModel.UMBRA)
        assertNull(ScaleModel.ONYX.statusUnitIndex)
        ScaleModel.entries.filter { it != ScaleModel.ONYX }.forEach {
            assertEquals(it.name, if (it in atByteFour) 4 else 2, it.statusUnitIndex)
        }
    }

    /** Every model declares non-empty, uppercase name prefixes, and no two models share one. */
    @Test
    fun `every model has name prefixes`() {
        val prefixes = ScaleModel.entries.flatMap { it.namePrefixes }
        assertEquals(prefixes.size, prefixes.toSet().size)
        for (model in ScaleModel.entries) {
            assertFalse(model.name, model.namePrefixes.isEmpty())
            assertTrue(model.name, model.namePrefixes.all { it.isNotEmpty() && it == it.uppercase() })
        }
    }

    /** The match ignores the case of ASCII letters only, so a non-ASCII letter never matches one. */
    @Test
    fun `only ASCII letters are folded`() {
        assertEquals(ScaleModel.PEARL_S, ScaleModel.fromAdvertisedName("pearls-1234"))
        // "ı" (dotless i) uppercases to "I" in some locales; the name must not match "PYXIS".
        assertNull(ScaleModel.fromAdvertisedName("pyxıs"))
    }
}
