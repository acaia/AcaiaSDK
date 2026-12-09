package co.acaia.sdk.session

import kotlinx.coroutines.delay

/** A point in time, or a length of time, in milliseconds. */
internal typealias Milliseconds = Long

/**
 * The time constants of a session. See section 4 of the Acaia Open Protocol.
 *
 * @property heartbeatInterval The time between two heartbeat commands.
 * @property notificationRequestDelay The time between the identify command and the notification
 *   request command.
 * @property livenessTimeout The time without a valid frame after which the connection counts as lost.
 * @property identifyRetryInterval The time after an identify command at which it is sent again,
 *   when the scale has sent no message by then.
 */
internal data class SessionTiming(
    val heartbeatInterval: Milliseconds,
    val notificationRequestDelay: Milliseconds,
    val livenessTimeout: Milliseconds,
    val identifyRetryInterval: Milliseconds = 1_000,
) {
    internal companion object {
        /** The values the protocol specifies. */
        val STANDARD: SessionTiming = SessionTiming(
            heartbeatInterval = 2_000,
            notificationRequestDelay = 150,
            livenessTimeout = 5_000,
        )
    }
}

/** A source of monotonic time that can also wait. */
internal interface SessionClock {
    /** The current time. Only differences between two values are meaningful. */
    val now: Milliseconds

    /**
     * Waits until [now] reaches [deadline]. Returns at once when it already has.
     *
     * @throws kotlinx.coroutines.CancellationException when the coroutine is cancelled while waiting.
     */
    suspend fun sleepUntil(deadline: Milliseconds)
}

/** The clock of the device: monotonic time, and the delay of the calling coroutine's dispatcher. */
internal object SystemClock : SessionClock {
    /** The number of nanoseconds in one millisecond. */
    private const val NANOSECONDS_PER_MILLISECOND = 1_000_000L

    /** The time from a fixed but arbitrary origin, not affected by changes of the wall clock. */
    override val now: Milliseconds get() = System.nanoTime() / NANOSECONDS_PER_MILLISECOND

    /** Waits for the time that remains until [deadline]. See [SessionClock.sleepUntil]. */
    override suspend fun sleepUntil(deadline: Milliseconds) {
        val remaining = deadline - now
        if (remaining > 0) {
            delay(remaining)
        }
    }
}
