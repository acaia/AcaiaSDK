package co.acaia.sdk.transport

import android.annotation.SuppressLint
import android.bluetooth.BluetoothAdapter
import android.bluetooth.BluetoothDevice
import android.bluetooth.le.ScanCallback
import android.bluetooth.le.ScanResult
import android.bluetooth.le.ScanSettings
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.os.Build
import android.os.SystemClock
import co.acaia.sdk.AcaiaException
import co.acaia.sdk.AcaiaException.BluetoothIssue
import co.acaia.sdk.support.Log
import co.acaia.sdk.support.confinedContext
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.channels.BufferOverflow
import kotlinx.coroutines.channels.SendChannel
import kotlinx.coroutines.channels.awaitClose
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.buffer
import kotlinx.coroutines.flow.callbackFlow
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull

/**
 * The transport that reaches scales over Bluetooth Low Energy.
 *
 * All mutable state is used in [scope] only, whose dispatcher runs one task at a time. The scan
 * and GATT callbacks of Android arrive on other threads and are forwarded there.
 *
 * @param context The application context.
 * @param accepts Returns `true` for the advertised names to report.
 */
@SuppressLint("MissingPermission") // BluetoothAccess.adapter checks the permissions before each use.
internal class AndroidBluetoothTransport(
    private val context: Context,
    private val accepts: (String) -> Boolean,
) : ScaleTransport {
    /** The scope for all Bluetooth work. */
    private val scope = CoroutineScope(SupervisorJob() + confinedContext())

    /**
     * The dispatcher of [scope] without its job. Work a caller waits for runs in it, so that
     * cancelling the caller cancels that work too.
     */
    private val confined = scope.coroutineContext.minusKey(Job)

    /** The running scans, each with the channel of its flow. */
    private val scans = mutableMapOf<Any, SendChannel<TransportDiscovery>>()

    /** The devices the scans reported, by Bluetooth address. */
    private val discovered = mutableMapOf<String, BluetoothDevice>()

    /** The links that are opening or open, by Bluetooth address. */
    private val links = mutableMapOf<String, AndroidBluetoothLink>()

    /** The adapter that runs the scan, or `null` while no scan runs. */
    private var scanningAdapter: BluetoothAdapter? = null

    /** Keeps the scan starts within the limit of Android. */
    private val throttle = ScanThrottle()

    /** A scan start that waits for the limit of Android, or `null`. */
    private var delayedStart: Job? = null

    /** Whether [stateReceiver] is registered. */
    private var receiverRegistered = false

    /** Receives the scan results on a Binder thread and forwards them to [scope]. */
    private val scanCallback = object : ScanCallback() {
        override fun onScanResult(callbackType: Int, result: ScanResult) {
            scope.launch { report(result) }
        }

        override fun onBatchScanResults(results: MutableList<ScanResult>) {
            val copy = results.toList()
            scope.launch { copy.forEach(::report) }
        }

        override fun onScanFailed(errorCode: Int) {
            scope.launch { scanFailed(errorCode) }
        }
    }

    /** Ends the scans and the links when Bluetooth is switched off. */
    private val stateReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) {
            val state = intent.getIntExtra(BluetoothAdapter.EXTRA_STATE, BluetoothAdapter.ERROR)
            scope.launch { stateChanged(state) }
        }
    }

    /** Scans for devices whose name is accepted. See [ScaleTransport.scan]. */
    override fun scan(): Flow<TransportDiscovery> = callbackFlow {
        val id = Any()
        withContext(confined) { beginScan(id, channel) }
        awaitClose { scope.launch { endScan(id) } }
    }.buffer(SCAN_BUFFER, BufferOverflow.DROP_OLDEST)

    /**
     * Opens a link to a device that a scan reported. See [ScaleTransport.connect].
     *
     * Cancelling the caller ends the attempt. A link that opens just as the caller is cancelled
     * is closed, since the caller never receives it.
     */
    override suspend fun connect(id: String): ScaleLink {
        var opened: AndroidBluetoothLink? = null
        try {
            return withContext(confined) { open(id).also { opened = it } }
        } catch (cancelled: CancellationException) {
            opened?.let { link -> withContext(NonCancellable + confined) { endLink(link, cancelled) } }
            throw cancelled
        }
    }

    // In `scope` from here on.

    /** Opens a link and waits until it is open, failed, or timed out. */
    private suspend fun open(id: String): AndroidBluetoothLink {
        BluetoothAccess.adapter(context)
        val device = discovered[id] ?: throw AcaiaException.ScaleNotFound()
        if (links[id] != null) {
            throw AcaiaException.ConnectionFailed()
        }
        registerReceiver()
        val link = AndroidBluetoothLink(id, scope) { ending, error -> endLink(ending, error) }
        links[id] = link
        Log.bluetooth.info("connecting to $id")
        try {
            link.connect(context, device)
            withTimeoutOrNull(BluetoothProfile.CONNECT_TIMEOUT_MILLIS) { link.opened.await() }
                ?: throw AcaiaException.ConnectionTimedOut()
            return link
        } catch (failure: Throwable) {
            // Failed, timed out, or cancelled: the attempt ends and its link is closed. When the
            // link already ended, this does nothing.
            endLink(link, failure)
            throw failure
        }
    }

    /** Registers a scan and starts scanning, or ends the scan when Bluetooth cannot be used. */
    private fun beginScan(id: Any, channel: SendChannel<TransportDiscovery>) {
        val adapter = try {
            BluetoothAccess.adapter(context).also { BluetoothAccess.checkLocationForScan(context) }
        } catch (unavailable: AcaiaException.BluetoothUnavailable) {
            Log.bluetooth.error("cannot scan", unavailable)
            channel.close(unavailable)
            return
        }
        registerReceiver()
        scans[id] = channel
        if (scanningAdapter == null && delayedStart == null) {
            startScanWithinLimit(adapter)
        }
    }

    /** Starts the scan now, or as soon as the limit of Android on scan starts allows. */
    private fun startScanWithinLimit(adapter: BluetoothAdapter) {
        val wait = throttle.delayBeforeStart(SystemClock.elapsedRealtime())
        if (wait <= 0) {
            startScan(adapter)
            return
        }
        // Android would silently report nothing to a scan started now.
        Log.bluetooth.info("too many scans started recently, starting in $wait ms")
        delayedStart = scope.launch {
            delay(wait)
            delayedStart = null
            if (scans.isNotEmpty()) {
                startScan(adapter)
            }
        }
    }

    /**
     * Starts the scan. Scales are recognised by name, so the scan cannot filter by service.
     *
     * A new scan joins the running one. Android reports each advertisement, so it also receives
     * the devices that were already reported.
     */
    private fun startScan(adapter: BluetoothAdapter) {
        val scanner = adapter.bluetoothLeScanner
        if (scanner == null) {
            failScans(AcaiaException.BluetoothUnavailable(BluetoothIssue.POWERED_OFF))
            return
        }
        val settings = ScanSettings.Builder().setScanMode(ScanSettings.SCAN_MODE_LOW_LATENCY).build()
        try {
            scanner.startScan(null, settings, scanCallback)
            throttle.started(SystemClock.elapsedRealtime())
            scanningAdapter = adapter
            Log.bluetooth.info("scan started")
        } catch (refused: SecurityException) {
            Log.bluetooth.error("scan refused", refused)
            failScans(AcaiaException.BluetoothUnavailable(BluetoothIssue.UNAUTHORIZED))
        }
    }

    /** Removes a scan and stops scanning when it was the last one. */
    private fun endScan(id: Any) {
        scans.remove(id)
        if (scans.isEmpty()) {
            stopScan()
        }
    }

    /** Stops the scan of the adapter, if one runs or waits to start. */
    private fun stopScan() {
        delayedStart?.cancel()
        delayedStart = null
        val adapter = scanningAdapter ?: return
        scanningAdapter = null
        try {
            // The scanner is gone while Bluetooth is off, and the scan with it.
            adapter.bluetoothLeScanner?.stopScan(scanCallback)
            Log.bluetooth.info("scan stopped")
        } catch (refused: SecurityException) {
            Log.bluetooth.error("stopping the scan was refused", refused)
        } catch (stopped: IllegalStateException) {
            // Android throws this when Bluetooth was switched off in the meantime, which also
            // ended the scan.
            Log.bluetooth.error("the scan had already stopped", stopped)
        }
    }

    /** Ends every running scan with an error. */
    private fun failScans(error: AcaiaException) {
        Log.bluetooth.error("scan failed", error)
        scans.values.forEach { it.close(error) }
        scans.clear()
        stopScan()
    }

    /** Reports a device whose name is accepted to every running scan. */
    private fun report(result: ScanResult) {
        if (scanningAdapter == null) {
            return
        }
        // Some advertisements omit the name. The system then offers the name it last saw.
        val name = result.scanRecord?.deviceName ?: deviceName(result.device) ?: return
        if (!accepts(name)) {
            return
        }
        val address = result.device.address
        discovered[address] = result.device
        val rssi = result.rssi.takeIf { it != BluetoothProfile.UNKNOWN_RSSI }
        val discovery = TransportDiscovery(address, name, rssi)
        // Each channel drops its oldest discovery when full, so sending fails only after the
        // scan ended. The discovery is then of no use.
        scans.values.forEach { it.trySend(discovery) }
    }

    /** The name the system last saw for a device, or `null`. */
    private fun deviceName(device: BluetoothDevice): String? = try {
        device.name
    } catch (refused: SecurityException) {
        Log.bluetooth.error("reading the name of ${device.address} was refused", refused)
        null
    }

    /** Ends the scans when Android cannot scan. */
    private fun scanFailed(errorCode: Int) {
        if (errorCode == ScanCallback.SCAN_FAILED_ALREADY_STARTED) {
            // A scan with this callback is running, so the scans receive its results.
            Log.bluetooth.info("the scan was already running")
            return
        }
        Log.bluetooth.error("scan failed with code $errorCode")
        scanningAdapter = null
        // Other codes mean that the Bluetooth stack cannot scan now. Switching Bluetooth off and
        // on usually recovers it, which is what POWERED_OFF asks of the user.
        val issue = if (errorCode == ScanCallback.SCAN_FAILED_FEATURE_UNSUPPORTED) {
            BluetoothIssue.UNSUPPORTED
        } else {
            BluetoothIssue.POWERED_OFF
        }
        failScans(AcaiaException.BluetoothUnavailable(issue))
    }

    /** Ends the scans and the links when Bluetooth is being switched off. */
    private fun stateChanged(state: Int) {
        Log.bluetooth.info("Bluetooth state changed to $state")
        if (state == BluetoothAdapter.STATE_ON || state == BluetoothAdapter.STATE_TURNING_ON) {
            return
        }
        links.values.toList().forEach { endLink(it, AcaiaException.ConnectionLost()) }
        discovered.clear()
        failScans(AcaiaException.BluetoothUnavailable(BluetoothIssue.POWERED_OFF))
    }

    /** Closes a link, for any reason, and forgets it. A link that already ended is left alone. */
    private fun endLink(link: AndroidBluetoothLink, error: Throwable) {
        if (links[link.address] !== link) {
            return
        }
        links.remove(link.address)
        Log.bluetooth.info("link to ${link.address} ended: $error")
        link.finish(error)
        link.release()
    }

    /** Registers [stateReceiver] at the first use. It stays registered as long as the transport. */
    private fun registerReceiver() {
        if (receiverRegistered) {
            return
        }
        val filter = IntentFilter(BluetoothAdapter.ACTION_STATE_CHANGED)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            context.registerReceiver(stateReceiver, filter, Context.RECEIVER_NOT_EXPORTED)
        } else {
            context.registerReceiver(stateReceiver, filter)
        }
        receiverRegistered = true
    }

    private companion object {
        /** The discoveries a slow collector can fall behind by before the oldest are dropped. */
        const val SCAN_BUFFER = 64
    }
}
