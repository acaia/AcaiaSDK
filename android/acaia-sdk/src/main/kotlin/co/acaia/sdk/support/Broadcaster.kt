package co.acaia.sdk.support

import kotlinx.coroutines.channels.BufferOverflow
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.flow

/**
 * Delivers a sequence of values to any number of [Flow] collectors.
 *
 * A collector subscribes when it starts collecting. It first receives the most recent values:
 * one by default, or as many as the broadcaster was created to replay. A collector that reads
 * slowly keeps only the newest [BUFFER_SIZE] values. After [finish], every collection completes
 * once it has received what it was sent, and a later collection receives the recent values and
 * then completes.
 *
 * The broadcaster can be used from any thread.
 *
 * @property replayCount The number of recent values a new collector receives first.
 */
internal class Broadcaster<T>(private val replayCount: Int = 1) {
    /** Guards the mutable state below. */
    private val lock = Any()

    /** The open subscriptions. */
    private val subscribers = mutableSetOf<Channel<T>>()

    /** The values sent most recently, oldest first. At most [replayCount] of them. */
    private var recent: List<T> = emptyList()

    /** Whether [finish] has been called. */
    private var isFinished = false

    /** The number of open subscriptions. */
    val subscriberCount: Int get() = synchronized(lock) { subscribers.size }

    /**
     * Returns a flow that, for each collection, yields the recent values, then every later one,
     * and completes when the broadcaster finishes.
     */
    fun stream(): Flow<T> = flow {
        val channel = subscribe()
        try {
            for (value in channel) {
                emit(value)
            }
        } finally {
            unsubscribe(channel)
        }
    }

    /** Delivers a value to every subscriber. Ignored after [finish]. */
    fun send(value: T) {
        synchronized(lock) {
            if (isFinished) {
                return
            }
            recent = (recent + value).takeLast(replayCount)
            // The channels drop their oldest value when full, so sending never fails or waits.
            subscribers.forEach { it.trySend(value) }
        }
    }

    /** Ends every subscription. Later subscribers receive the recent values and then the end. */
    fun finish() {
        val open = synchronized(lock) {
            isFinished = true
            subscribers.toList().also { subscribers.clear() }
        }
        open.forEach { it.close() }
    }

    /** Opens a subscription that already holds the recent values. */
    private fun subscribe(): Channel<T> {
        val channel = Channel<T>(BUFFER_SIZE, BufferOverflow.DROP_OLDEST)
        synchronized(lock) {
            recent.forEach { channel.trySend(it) }
            if (isFinished) {
                channel.close()
            } else {
                subscribers += channel
            }
        }
        return channel
    }

    /** Closes one subscription. */
    private fun unsubscribe(channel: Channel<T>) {
        synchronized(lock) {
            subscribers -= channel
        }
        channel.close()
    }

    internal companion object {
        /** The number of unread values a subscriber keeps. */
        const val BUFFER_SIZE: Int = 64
    }
}
