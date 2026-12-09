package co.acaia.sdk.example

import android.app.Application
import android.os.Build
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import co.acaia.sdk.AcaiaCentral
import co.acaia.sdk.AcaiaException
import co.acaia.sdk.AcaiaScale
import co.acaia.sdk.ConnectionState
import co.acaia.sdk.DisconnectReason
import co.acaia.sdk.DiscoveredScale
import co.acaia.sdk.EventIntervals
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch

/**
 * The state of the scan screen. Each step is started by the user: scanning, connecting, opening a
 * connected scale, and disconnecting.
 *
 * The view model owns the connections. A scale stays connected when its screen closes, until the
 * user disconnects it or the link drops.
 */
class ScanViewModel(application: Application) : AndroidViewModel(application) {
    /** Where to look for scales. */
    enum class Source(val label: String) {
        /** Real scales, over Bluetooth. */
        BLUETOOTH("Bluetooth"),

        /** The simulated scale that is built into the SDK. */
        SIMULATED("Simulated"),
    }

    /** The connection state of a scale in the list. */
    enum class ConnectionStatus {
        /** Not connected. */
        DISCONNECTED,

        /** A connection attempt is in progress. */
        CONNECTING,

        /** Connected and sending data. */
        CONNECTED,
    }

    /** Where to look for scales. Change it with [selectSource]. */
    var source: Source by mutableStateOf(initialSource())
        private set

    /** Whether a scan is running. */
    var isScanning: Boolean by mutableStateOf(false)
        private set

    /** The scales found by the scans, and the scales that are connected. */
    val scales: List<DiscoveredScale> get() = foundScales

    /** The last error, as text for the user. */
    var errorMessage: String? by mutableStateOf(null)
        private set

    /** Why the last scan could not run, when the user can fix it, or `null`. Shown with [errorMessage]. */
    var scanIssue: AcaiaException.BluetoothIssue? by mutableStateOf(null)
        private set

    /** The screen state of the scale that is open, or `null` while the list shows. */
    var opened: ScaleViewModel? by mutableStateOf(null)
        private set

    /** Backs [scales]. */
    private val foundScales = mutableStateListOf<DiscoveredScale>()

    /** The connected scales, by the identifier of the scale. */
    private val connections = mutableStateMapOf<String, AcaiaScale>()

    /** The screen state of each connected scale, by identifier. It lasts as long as the connection. */
    private val screens = mutableMapOf<String, ScaleViewModel>()

    /** The scales a connection attempt is in progress for, by identifier. */
    private val connecting = mutableStateMapOf<String, Unit>()

    /** The source each scale was found on, so that it is connected through the same central. */
    private val origins = mutableMapOf<String, Source>()

    /**
     * One central per source, created when the source is first used. The Bluetooth central is
     * created only when Bluetooth is selected.
     */
    private val centrals = mutableMapOf<Source, AcaiaCentral>()

    /** The running scan. */
    private var scanJob: Job? = null

    /** When `true`, the app connects to the first scale it finds. Set from the launch intent. */
    private var autoConnect = false

    /** When `true`, the app also opens the screen of the scale it connected to automatically. */
    private var autoOpen = false

    /** Disconnects the scales when the view model is cleared, after [viewModelScope] is cancelled. */
    private val cleanupScope = CoroutineScope(SupervisorJob() + Dispatchers.Default)

    /**
     * Starts the demonstration the launch intent asks for, if any.
     *
     * @param connect Scan and connect to the first scale found.
     * @param open Also open the screen of that scale.
     */
    fun runLaunchOptions(connect: Boolean, open: Boolean) {
        autoConnect = connect
        autoOpen = open
        if (connect && !isScanning && connections.isEmpty()) {
            startScan()
        }
    }

    /** Selects where to look for scales. Changing it stops the scan. */
    fun selectSource(selected: Source) {
        if (selected != source) {
            source = selected
            stopScan()
            removeDisconnectedScales()
        }
    }

    // Step 1: scan

    /** Starts a scan on the selected source. Scales that are not connected leave the list. */
    fun startScan() {
        stopScan()
        removeDisconnectedScales()
        showError(null)
        isScanning = true
        val scanned = source
        val central = central(scanned)
        scanJob = viewModelScope.launch {
            try {
                central.scan().collect { found(it, scanned) }
                isScanning = false
            } catch (cancelled: CancellationException) {
                // Stopped by stopScan(), which has already updated the state.
                throw cancelled
            } catch (failure: Exception) {
                showError(describe(failure), (failure as? AcaiaException.BluetoothUnavailable)?.issue)
                isScanning = false
            }
        }
    }

    /** Stops the running scan. The scales found so far stay in the list. */
    fun stopScan() {
        scanJob?.cancel()
        scanJob = null
        isScanning = false
    }

    // Step 2: connect

    /** The connection state of a scale in the list. */
    fun status(scale: DiscoveredScale): ConnectionStatus = when {
        connections.containsKey(scale.id) -> ConnectionStatus.CONNECTED
        connecting.containsKey(scale.id) -> ConnectionStatus.CONNECTING
        else -> ConnectionStatus.DISCONNECTED
    }

    /**
     * Connects to a scale. The scale stays connected until [disconnect] or a lost link.
     *
     * The scan stops first, because Android connects less reliably while it scans.
     */
    fun connect(scale: DiscoveredScale) {
        if (status(scale) != ConnectionStatus.DISCONNECTED) {
            return
        }
        stopScan()
        connecting[scale.id] = Unit
        showError(null)
        viewModelScope.launch {
            try {
                val connected = central(origins[scale.id] ?: source).connect(scale, EVENT_INTERVALS)
                connections[scale.id] = connected
                screens[scale.id] = ScaleViewModel(connected, viewModelScope)
                watch(connected)
                if (autoOpen) {
                    open(scale)
                }
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (failure: Exception) {
                showError(describe(failure))
            } finally {
                connecting.remove(scale.id)
            }
        }
    }

    // Step 3: open

    /** Shows the screen of a connected scale. */
    fun open(scale: DiscoveredScale) {
        opened = screens[scale.id] ?: return
    }

    /** Closes the screen of the scale. The scale stays connected. */
    fun closeScale() {
        opened = null
    }

    // Step 4: disconnect

    /** Disconnects a scale and closes its screen if it is open. */
    fun disconnect(id: String) {
        val connected = connections[id] ?: return
        val screen = screens[id]
        viewModelScope.launch {
            connected.disconnect()
            connectionEnded(connected, wasLost = false)
            if (opened != null && opened === screen) {
                opened = null
            }
        }
    }

    /** Disconnects every scale. The SDK does not close a link that is no longer referenced. */
    override fun onCleared() {
        val remaining = connections.values.toList()
        connections.clear()
        remaining.forEach { scale -> cleanupScope.launch { scale.disconnect() } }
    }

    /** Returns the central for a source, creating it at the first use. */
    private fun central(source: Source): AcaiaCentral = centrals.getOrPut(source) {
        when (source) {
            Source.SIMULATED -> AcaiaCentral.simulated()
            Source.BLUETOOTH -> AcaiaCentral(getApplication())
        }
    }

    /** Adds a scale to the list, or updates it when it is already there. */
    private fun found(scale: DiscoveredScale, source: Source) {
        origins[scale.id] = source
        val index = foundScales.indexOfFirst { it.id == scale.id }
        if (index >= 0) {
            foundScales[index] = scale
        } else {
            foundScales += scale
        }
        if (autoConnect && connections.isEmpty() && connecting.isEmpty()) {
            connect(scale)
        }
    }

    /** Removes the scales that are neither connected nor connecting from the list. */
    private fun removeDisconnectedScales() {
        foundScales.removeAll { status(it) == ConnectionStatus.DISCONNECTED }
    }

    /** Follows the connection state of a scale, so that the list shows when the link drops. */
    private fun watch(scale: AcaiaScale) {
        viewModelScope.launch {
            scale.connectionStates.collect { state ->
                if (state is ConnectionState.Disconnected) {
                    connectionEnded(scale, wasLost = state.reason == DisconnectReason.CONNECTION_LOST)
                }
            }
        }
    }

    /** Forgets a connection that ended. */
    private fun connectionEnded(scale: AcaiaScale, wasLost: Boolean) {
        if (connections[scale.id] !== scale) {
            return
        }
        connections.remove(scale.id)
        // An open screen keeps its state, so that it can say that the connection was lost.
        screens.remove(scale.id)
        if (wasLost) {
            showError("The connection to ${scale.name} was lost.")
        }
    }

    /**
     * Shows an error, or clears it with `null`.
     *
     * @param issue Why a scan could not run, for the screen to offer a fix.
     */
    fun showError(message: String?, issue: AcaiaException.BluetoothIssue? = null) {
        errorMessage = message
        scanIssue = issue
    }

    companion object {
        /**
         * How often the app asks a scale to report: the weight every 0.1 seconds, the timer every
         * 0.2 seconds, and the battery level every 20 seconds.
         */
        val EVENT_INTERVALS: EventIntervals = EventIntervals(weight = 0.1, timer = 0.2, battery = 20.0)

        /** The text for an error: its message, or its type when it has none. */
        fun describe(error: Throwable): String = error.message ?: error.javaClass.simpleName

        /**
         * The source to start with: the simulated scale in the emulator, which has no Bluetooth,
         * and real scales on a device.
         */
        private fun initialSource(): Source = if (isEmulator()) Source.SIMULATED else Source.BLUETOOTH

        /** Whether the app runs in the Android emulator. */
        private fun isEmulator(): Boolean =
            Build.HARDWARE in setOf("ranchu", "goldfish") ||
                Build.FINGERPRINT.startsWith("generic") ||
                Build.PRODUCT.contains("sdk")
    }
}
