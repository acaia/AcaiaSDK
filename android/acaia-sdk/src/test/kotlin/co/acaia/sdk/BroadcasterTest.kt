@file:OptIn(ExperimentalCoroutinesApi::class)

package co.acaia.sdk

import co.acaia.sdk.support.Broadcaster
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.onEach
import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class BroadcasterTest {
    /** Every subscriber receives every value sent after it subscribed. */
    @Test
    fun `delivers values to every subscriber`() = runTest {
        val broadcaster = Broadcaster<Int>()
        val (first, firstJob) = collectInto(broadcaster.stream())
        val (second, secondJob) = collectInto(broadcaster.stream())
        assertEquals(2, broadcaster.subscriberCount)
        broadcaster.send(1)
        broadcaster.send(2)
        broadcaster.finish()
        firstJob.join()
        secondJob.join()
        assertEquals(listOf(1, 2), first)
        assertEquals(listOf(1, 2), second)
    }

    /** A new subscriber starts with the latest value. */
    @Test
    fun `a new subscriber receives the latest value first`() = runTest {
        val broadcaster = Broadcaster<Int>()
        broadcaster.send(1)
        broadcaster.send(2)
        val (late, job) = collectInto(broadcaster.stream())
        broadcaster.send(3)
        broadcaster.finish()
        job.join()
        assertEquals(listOf(2, 3), late)
    }

    /** A broadcaster created to replay several values gives a new subscriber the most recent ones. */
    @Test
    fun `replays as many recent values as asked for`() = runTest {
        val broadcaster = Broadcaster<Int>(replayCount = 3)
        (1..5).forEach(broadcaster::send)
        val (late, job) = collectInto(broadcaster.stream())
        broadcaster.send(6)
        broadcaster.finish()
        job.join()
        assertEquals(listOf(3, 4, 5, 6), late)
        assertEquals(listOf(4, 5, 6), broadcaster.stream().toList())
    }

    /** After the end, a subscriber receives the latest value and then the end. */
    @Test
    fun `subscribing after finish yields the latest value and ends`() = runTest {
        val broadcaster = Broadcaster<Int>()
        broadcaster.send(7)
        broadcaster.finish()
        broadcaster.send(8)
        assertEquals(listOf(7), broadcaster.stream().toList())
        assertEquals(0, broadcaster.subscriberCount)
    }

    /** A subscriber that stops collecting is removed. */
    @Test
    fun `a cancelled subscriber is removed`() = runTest {
        val broadcaster = Broadcaster<Int>()
        val reader = launch(UnconfinedTestDispatcher(testScheduler)) { broadcaster.stream().collect {} }
        assertTrue(eventually { broadcaster.subscriberCount == 1 })
        reader.cancel()
        reader.join()
        assertEquals(0, broadcaster.subscriberCount)
    }

    /**
     * A subscriber that does not read keeps only the newest values. The first value was already
     * handed to the collector, which holds it while it is blocked.
     */
    @Test
    fun `a slow subscriber keeps the newest values`() = runTest {
        val broadcaster = Broadcaster<Int>()
        val gate = CompletableDeferred<Unit>()
        val (slow, job) = collectInto(broadcaster.stream().onEach { gate.await() })
        val count = Broadcaster.BUFFER_SIZE + 10
        (1..count).forEach(broadcaster::send)
        broadcaster.finish()
        gate.complete(Unit)
        job.join()
        assertEquals(listOf(1) + ((count - Broadcaster.BUFFER_SIZE + 1)..count).toList(), slow)
    }
}
