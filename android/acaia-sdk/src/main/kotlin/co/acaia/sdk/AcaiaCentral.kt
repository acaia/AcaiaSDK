package co.acaia.sdk

import android.content.Context
import co.acaia.sdk.protocol.ScaleModel
import co.acaia.sdk.session.SessionClock
import co.acaia.sdk.session.SessionTiming
import co.acaia.sdk.session.SystemClock
import co.acaia.sdk.simulator.SimulatedTransport
import co.acaia.sdk.support.Log
import co.acaia.sdk.support.confinedContext
import co.acaia.sdk.transport.AndroidBluetoothTransport
import co.acaia.sdk.transport.BluetoothAccess
import co.acaia.sdk.transport.ScaleTransport
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.catch
import kotlinx.coroutines.flow.mapNotNull
import kotlinx.coroutines.flow.onStart
import kotlin.coroutines.CoroutineContext

/**
 * Finds Acaia scales and connects to them.
 *
 * ```kotlin
 * val central = AcaiaCentral(context)
 * val discovered = central.scan().first()
 * val scale = central.connect(discovered)
 * ```
 *
 * Create one instance and keep it for as long as the application uses scales.
 */
public class AcaiaCentral internal constructor(
    /** Finds devices and opens links. */
    private val transport: ScaleTransport,
    /** The time constants of the sessions this central creates. */
    private val timing: SessionTiming = SessionTiming.STANDARD,
    /** The clock of the sessions this central creates. */
    private val clock: SessionClock = SystemClock,
    /** Creates the coroutine context of each scale. Its dispatcher must run one task at a time. */
    private val scaleContext: () -> CoroutineContext = ::confinedContext,
) {
    /**
     * Creates a central that reaches scales over Bluetooth Low Energy.
     *
     * The application must hold [requiredPermissions] before it scans or connects. Without them,
     * [scan] and [connect] fail with [AcaiaException.BluetoothUnavailable].
     *
     * @param context Any context. The central keeps the application context only.
     */
    public constructor(context: Context) : this(
        AndroidBluetoothTransport(context.applicationContext) { ScaleModel.fromAdvertisedName(it) != null },
    )

    /**
     * Scans for supported scales.
     *
     * Each collection runs its own scan, until the collector stops collecting or is cancelled,
     * for example with `first()` or `take(n)`. A scale can be reported more than once.
     *
     * @return A flow of the scales found. It fails with [AcaiaException.BluetoothUnavailable]
     *   when Bluetooth cannot be used.
     */
    public fun scan(): Flow<DiscoveredScale> = transport.scan()
        .onStart { Log.central.info("scan started") }
        .mapNotNull { discovery ->
            ScaleModel.fromAdvertisedName(discovery.name)?.let { model ->
                DiscoveredScale(discovery.id, discovery.name, discovery.rssi, model)
            }
        }
        .catch { error ->
            Log.central.error("scan failed", error)
            throw error
        }

    /**
     * Connects to a scale and waits until it sends data.
     *
     * Stop the scan first: Android connects less reliably while it scans. When the first attempt
     * fails, as it often does on Android, a second one is made before this function fails.
     *
     * @param scale A scale that [scan] reported.
     * @param intervals How often the scale reports the weight, the timer, and the battery level.
     *   [AcaiaScale.setEventIntervals] changes them later.
     * @return The connected scale.
     * @throws AcaiaException when the connection cannot be established.
     * @throws CancellationException when the calling coroutine is cancelled.
     */
    public suspend fun connect(scale: DiscoveredScale, intervals: EventIntervals = EventIntervals.STANDARD): AcaiaScale {
        Log.central.info("connecting to ${scale.name}")
        try {
            val link = transport.connect(scale.id)
            val connected = AcaiaScale(scale, link, timing, clock, intervals, scaleContext())
            connected.start()
            return connected
        } catch (cancellation: CancellationException) {
            Log.central.info("connecting to ${scale.name} was cancelled")
            throw cancellation
        } catch (error: Exception) {
            Log.central.error("connecting to ${scale.name} failed", error)
            throw error
        }
    }

    public companion object {
        /**
         * The runtime permissions to request before scanning: from Android 12, the permissions to
         * scan for and to connect to nearby devices; before, the precise location permission,
         * which scanning needs there.
         */
        public val requiredPermissions: List<String>
            get() = BluetoothAccess.requiredPermissions()

        /**
         * Creates a central that offers one simulated Onyx and needs no hardware.
         *
         * Use it in the Android emulator, in previews, and in tests. The simulated scale carries a
         * load that rises and holds in a repeating cycle, and it answers the tare, timer, and
         * status request commands.
         */
        public fun simulated(): AcaiaCentral = AcaiaCentral(SimulatedTransport())
    }
}
