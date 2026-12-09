@file:OptIn(ExperimentalCoroutinesApi::class)

package co.acaia.sdk

import co.acaia.sdk.protocol.Bytes
import co.acaia.sdk.session.Milliseconds
import co.acaia.sdk.session.SessionClock
import co.acaia.sdk.transport.ScaleLink
import co.acaia.sdk.transport.ScaleTransport
import co.acaia.sdk.transport.TransportDiscovery
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.Job
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.firstOrNull
import kotlinx.coroutines.flow.flow
import kotlinx.coroutines.flow.onCompletion
import kotlinx.coroutines.flow.receiveAsFlow
import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.TestCoroutineScheduler
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.currentTime
import kotlinx.coroutines.withTimeoutOrNull
import java.util.concurrent.atomic.AtomicInteger

/** A clock that reads the virtual time of a test scheduler and waits in it. */
internal class TestClock(private val scheduler: TestCoroutineScheduler) : SessionClock {
    override val now: Milliseconds get() = scheduler.currentTime

    override suspend fun sleepUntil(deadline: Milliseconds) {
        val remaining = deadline - now
        if (remaining > 0) {
            delay(remaining)
        }
    }
}

/** Polls a condition in virtual time until it holds or the timeout passes. */
internal suspend fun TestScope.eventually(timeout: Milliseconds = 3_000, condition: () -> Boolean): Boolean {
    val deadline = currentTime + timeout
    while (currentTime < deadline) {
        if (condition()) {
            return true
        }
        delay(5)
    }
    return condition()
}

/** Returns the first element of a flow that matches, or `null` when none arrives in time. */
internal suspend fun <T> firstValue(flow: Flow<T>, timeout: Milliseconds = 3_000, matches: (T) -> Boolean = { true }): T? =
    withTimeoutOrNull(timeout) { flow.firstOrNull(matches) }

/** Starts collecting a flow at once, into a list, until the flow completes or the test ends. */
internal fun <T> TestScope.collectInto(flow: Flow<T>): Pair<List<T>, Job> {
    val values = mutableListOf<T>()
    val job = backgroundScope.launch(UnconfinedTestDispatcher(testScheduler)) { flow.toList(values) }
    return values to job
}

/** A link that a test controls: it records writes and delivers the bytes the test pushes. */
internal class FakeLink : ScaleLink {
    /** Feeds [incoming]. */
    private val channel = Channel<Bytes>(Channel.UNLIMITED)

    override val incoming: Flow<Bytes> = channel.receiveAsFlow()

    /** Guards the mutable state below. */
    private val lock = Any()

    /** The writes received so far. */
    private val recordedWrites = mutableListOf<Bytes>()

    /** Whether [close] has been called. */
    private var closed = false

    /** When `true`, every write fails. */
    private var failing = false

    /** The writes received so far, in order. */
    val writes: List<Bytes> get() = synchronized(lock) { recordedWrites.toList() }

    /** Whether the SDK closed the link. */
    val isClosed: Boolean get() = synchronized(lock) { closed }

    /** Makes every later write fail. */
    fun failWrites() {
        synchronized(lock) { failing = true }
    }

    /** Delivers bytes as one notification from the scale. */
    fun push(bytes: Bytes) {
        channel.trySend(bytes)
    }

    /** Ends the link from the scale's side. */
    fun drop() {
        channel.close()
    }

    /** Ends the link with an error, so that reading from it throws [error]. */
    fun fail(error: Throwable) {
        channel.close(error)
    }

    override suspend fun write(bytes: Bytes) {
        synchronized(lock) {
            if (failing) {
                throw AcaiaException.NotConnected()
            }
            recordedWrites += bytes
        }
    }

    override suspend fun close() {
        synchronized(lock) { closed = true }
        channel.close()
    }
}

/**
 * A transport that a test controls: it reports fixed discoveries and hands out one link.
 *
 * @property discoveries The devices a scan reports.
 * @property link The link every connection returns.
 * @property scanError The error a scan ends with, if any.
 * @property staysOpen When `true`, a scan stays open after its discoveries, like a real scan.
 */
internal class FakeTransport(
    private val discoveries: List<TransportDiscovery>,
    private val link: FakeLink,
    private val scanError: AcaiaException? = null,
    private val staysOpen: Boolean = false,
) : ScaleTransport {
    /** The number of scans that have ended, for any reason. */
    val endedScanCount = AtomicInteger(0)

    override fun scan(): Flow<TransportDiscovery> = flow {
        discoveries.forEach { emit(it) }
        if (staysOpen) {
            awaitCancellation()
        }
        scanError?.let { throw it }
    }.onCompletion { endedScanCount.incrementAndGet() }

    override suspend fun connect(id: String): ScaleLink {
        if (discoveries.none { it.id == id }) {
            throw AcaiaException.ScaleNotFound()
        }
        return link
    }
}
