package co.acaia.sdk

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Test
import java.math.BigDecimal

/** Weight readings compare by value, like the Decimal of the Swift SDK. */
class WeightTest {
    /** A stable reading in grams with one decimal place. */
    private fun grams(value: String) = Weight(BigDecimal(value), WeightUnit.GRAMS, 1, isStable = true)

    @Test
    fun `numerically equal values are equal`() {
        assertEquals(grams("2.6"), grams("2.60"))
        assertEquals(grams("2.6").hashCode(), grams("2.60").hashCode())
        assertEquals(grams("0"), grams("0.0"))
        assertEquals(grams("0").hashCode(), grams("0.0").hashCode())
    }

    @Test
    fun `different values or properties are not equal`() {
        assertNotEquals(grams("2.6"), grams("2.7"))
        assertNotEquals(grams("2.6"), grams("2.6").copy(unit = WeightUnit.OUNCES))
        assertNotEquals(grams("2.6"), grams("2.6").copy(isStable = false))
        assertNotEquals(grams("2.6"), grams("2.6").copy(decimalPlaces = 2))
    }
}
