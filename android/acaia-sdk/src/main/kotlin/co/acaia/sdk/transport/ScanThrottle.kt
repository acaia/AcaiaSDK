package co.acaia.sdk.transport

/**
 * Keeps scan starts within the limit of Android: from Android 7, an application that starts more
 * than [MAX_STARTS] scans in [WINDOW_MILLIS] receives no results, without any error.
 *
 * A start that would exceed the limit waits until the oldest start leaves the window.
 */
internal class ScanThrottle {
    /** The times of the recent starts, oldest first, in milliseconds. */
    private val starts = ArrayDeque<Long>()

    /**
     * How long a start at [now] must wait to stay within the limit, in milliseconds.
     *
     * @param now The current time, in milliseconds of a monotonic clock.
     * @return 0 when the scan can start now.
     */
    fun delayBeforeStart(now: Long): Long {
        forgetOldStarts(now)
        if (starts.size < MAX_STARTS) {
            return 0
        }
        return starts.first() + WINDOW_MILLIS - now
    }

    /** Records a scan that started at [now]. */
    fun started(now: Long) {
        forgetOldStarts(now)
        starts.addLast(now)
    }

    /** Drops the starts that have left the window. */
    private fun forgetOldStarts(now: Long) {
        while (starts.isNotEmpty() && now - starts.first() >= WINDOW_MILLIS) {
            starts.removeFirst()
        }
    }

    companion object {
        /** The most scans Android lets an application start in [WINDOW_MILLIS]. */
        const val MAX_STARTS: Int = 5

        /** The window of the limit, in milliseconds. */
        const val WINDOW_MILLIS: Long = 30_000
    }
}
