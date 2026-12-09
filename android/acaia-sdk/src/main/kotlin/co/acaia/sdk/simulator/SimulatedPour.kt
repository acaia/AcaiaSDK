package co.acaia.sdk.simulator

import co.acaia.sdk.session.Milliseconds

/**
 * The load the simulated scale carries over time: a repeating pour.
 *
 * The platform is empty, then the load rises at a constant rate, then it holds. At the end of the
 * cycle the load returns to zero, as if the cup were removed.
 */
internal object SimulatedPour {
    /** The length of one cycle. */
    const val CYCLE: Milliseconds = 20_000

    /** The time in the cycle at which the load starts to rise. */
    const val POUR_START: Milliseconds = 2_000

    /** The time in the cycle at which the load stops rising. */
    const val POUR_END: Milliseconds = 12_000

    /** The load at the end of the pour, in tenths of a gram. */
    const val FULL_LOAD: Int = 1_800

    /**
     * The load at a point in time.
     *
     * @param elapsed The time since the simulation started.
     * @return The load in tenths of a gram.
     */
    fun load(elapsed: Milliseconds): Int {
        val position = maxOf(elapsed, 0L) % CYCLE
        if (position <= POUR_START) {
            return 0
        }
        if (position >= POUR_END) {
            return FULL_LOAD
        }
        return (FULL_LOAD * (position - POUR_START) / (POUR_END - POUR_START)).toInt()
    }
}
