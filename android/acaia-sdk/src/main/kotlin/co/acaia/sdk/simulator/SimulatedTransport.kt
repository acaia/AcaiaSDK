package co.acaia.sdk.simulator

import co.acaia.sdk.AcaiaException
import co.acaia.sdk.protocol.Bytes
import co.acaia.sdk.session.Milliseconds
import co.acaia.sdk.session.SessionClock
import co.acaia.sdk.session.SystemClock
import co.acaia.sdk.support.confinedContext
import co.acaia.sdk.transport.ScaleLink
import co.acaia.sdk.transport.ScaleTransport
import co.acaia.sdk.transport.TransportDiscovery
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.flow
import kotlinx.coroutines.flow.receiveAsFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.util.UUID
import kotlin.coroutines.ContinuationInterceptor
import kotlin.coroutines.CoroutineContext

/**
 * A transport that offers one simulated Onyx and needs no hardware.
 *
 * @param clock The clock the simulated scale runs on.
 * @param context The coroutine context the simulated links run in. Its dispatcher must run one
 *   task at a time. By default, each link gets its own such view of [Dispatchers.Default].
 */
internal class SimulatedTransport(
    private val clock: SessionClock = SystemClock,
    private val context: () -> CoroutineContext = ::confinedContext,
) : ScaleTransport {
    /** The one device a scan reports. */
    private val discovery = TransportDiscovery(UUID.randomUUID().toString(), SCALE_NAME, RSSI)

    /** Reports the simulated scale. See [ScaleTransport.scan]. */
    override fun scan(): Flow<TransportDiscovery> = flow {
        emit(discovery)
        // Like a real scan, the flow stays open until the collector stops.
        awaitCancellation()
    }

    /** Opens a link to the simulated scale. See [ScaleTransport.connect]. */
    override suspend fun connect(id: String): ScaleLink {
        if (id != discovery.id) {
            throw AcaiaException.ScaleNotFound()
        }
        val link = SimulatedLink(clock, SimulatedPour::load, context())
        link.start()
        return link
    }

    internal companion object {
        /** The name the simulated scale advertises. */
        const val SCALE_NAME: String = "ACAIAM-O SIMULATED"

        /** The signal strength the simulated scale reports, in dBm. */
        private const val RSSI = -50
    }
}

/**
 * A link to a simulated scale that runs in real time, or in the virtual time of a test clock.
 *
 * All mutable state is used on the dispatcher of [context] only, which runs one task at a time.
 *
 * @param clock The clock the simulated scale runs on.
 * @param load The load in tenths of a gram, as a function of the time since the link opened.
 * @param context The context to run in. Its dispatcher must run one task at a time.
 */
internal class SimulatedLink(
    private val clock: SessionClock,
    private val load: (Milliseconds) -> Int,
    context: CoroutineContext,
) : ScaleLink {
    /** Runs the task that produces notifications. */
    private val scope = CoroutineScope(context + SupervisorJob(context[Job]))

    /** The dispatcher that confines the state of the link. */
    private val confined = context[ContinuationInterceptor] as? CoroutineDispatcher ?: Dispatchers.Default

    /** Feeds [incoming]. */
    private val channel = Channel<Bytes>(Channel.UNLIMITED)

    /** The bytes the simulated scale sends. See [ScaleLink.incoming]. */
    override val incoming: Flow<Bytes> = channel.receiveAsFlow()

    /** The simulated scale. */
    private val scale = SimulatedScaleCore()

    /** When the link opened. */
    private var openedAt: Milliseconds = 0

    /** The task that produces notifications, or `null` when the link is not open. */
    private var runner: Job? = null

    /** Opens the link. */
    suspend fun start(): Unit = withContext(confined) {
        if (runner != null) {
            return@withContext
        }
        openedAt = clock.now
        runner = scope.launch {
            while (isActive) {
                clock.sleepUntil(clock.now + STEP_INTERVAL)
                step()
            }
        }
    }

    /** Passes one write to the simulated scale. See [ScaleLink.write]. */
    override suspend fun write(bytes: Bytes): Unit = withContext(confined) {
        if (runner == null) {
            throw AcaiaException.NotConnected()
        }
        scale.receive(bytes, clock.now)
    }

    /** Closes the link. See [ScaleLink.close]. */
    override suspend fun close(): Unit = withContext(confined) {
        runner?.cancel()
        runner = null
        channel.close()
    }

    /** Moves the simulated scale to the current time and delivers its notifications. */
    private fun step() {
        val now = clock.now
        scale.setLoad(load(now - openedAt))
        // The channel has no limit and is closed only on this dispatcher, after the runner stops.
        scale.advance(now).forEach { channel.trySend(it) }
    }

    private companion object {
        /** How often the link asks the simulated scale for notifications. */
        const val STEP_INTERVAL: Milliseconds = 20
    }
}
