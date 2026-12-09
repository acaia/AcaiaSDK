package co.acaia.sdk.transport

import android.annotation.SuppressLint
import android.bluetooth.BluetoothDevice
import android.bluetooth.BluetoothGatt
import android.bluetooth.BluetoothGattCallback
import android.bluetooth.BluetoothGattCharacteristic
import android.bluetooth.BluetoothGattDescriptor
import android.bluetooth.BluetoothProfile.STATE_CONNECTED
import android.bluetooth.BluetoothStatusCodes
import android.content.Context
import android.os.Build
import co.acaia.sdk.AcaiaException
import co.acaia.sdk.protocol.Bytes
import co.acaia.sdk.protocol.toByteArray
import co.acaia.sdk.protocol.toBytes
import co.acaia.sdk.support.Log
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.receiveAsFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.util.UUID

/**
 * A link to one scale over Bluetooth Low Energy.
 *
 * After the connection is made, the link waits a moment, finds which service of the protocol the
 * scale offers, exchanges the ATT MTU, turns notifications on, and writes the descriptor that
 * enables them. Only when that write succeeds does the link count as open. When an attempt fails before that, or its
 * connection is not made within [BluetoothProfile.ATTEMPT_TIMEOUT_MILLIS], the link closes it and
 * makes one more ([BluetoothProfile.CONNECT_ATTEMPTS]).
 *
 * Android runs one GATT operation at a time, so the link keeps at most one write in flight and
 * queues the others. Every GATT callback is forwarded to [scope], whose dispatcher runs one task at
 * a time. All mutable state is used there only.
 *
 * @property address The Bluetooth address of the scale.
 * @param scope The scope of the transport. Its dispatcher runs one task at a time.
 * @param end Asks the transport to close this link, with the reason. Call it in [scope].
 */
@SuppressLint("MissingPermission") // The transport checks the permissions before it creates a link.
internal class AndroidBluetoothLink(
    val address: String,
    private val scope: CoroutineScope,
    private val end: (AndroidBluetoothLink, Throwable) -> Unit,
) : ScaleLink {
    /** The dispatcher of [scope] without its job, so that a cancelled caller cancels its own call. */
    private val confined = scope.coroutineContext.minusKey(Job)

    /** Completes when the link is open, or fails with the reason it could not open. */
    val opened: CompletableDeferred<Unit> = CompletableDeferred()

    /** Feeds [incoming]. */
    private val notifications = Channel<Bytes>(Channel.UNLIMITED)

    override val incoming: Flow<Bytes> = notifications.receiveAsFlow()

    /** The application context, kept for the next connection attempt. Set by [connect]. */
    private lateinit var context: Context

    /** The device to connect to. Set by [connect]. */
    private lateinit var device: BluetoothDevice

    /** The number of connection attempts made so far. */
    private var attempts = 0

    /**
     * Gives up on the current attempt when its connection is not made in time. `null` once the
     * connection is made.
     */
    private var attemptDeadline: Job? = null

    /**
     * The GATT client of the current connection attempt. `null` before [connect], between two
     * attempts, and after [release]. Callbacks from any other client are ignored.
     */
    private var gatt: BluetoothGatt? = null

    /** The service of the protocol that the scale offers. `null` until it is found. */
    private var service: ScaleService? = null

    /**
     * The characteristic to enable notifications on once the MTU exchange has ended. `null` when
     * no exchange is in progress.
     */
    private var awaitingMtu: BluetoothGattCharacteristic? = null

    /** The characteristic to write commands to. `null` until it is found and after the link closes. */
    private var writeCharacteristic: BluetoothGattCharacteristic? = null

    /** The writes the scale has not accepted yet, oldest first. */
    private val pendingWrites = ArrayDeque<ByteArray>()

    /** Whether a write was handed to Android and its callback has not arrived yet. */
    private var writeInFlight = false

    /** The retry of a write that Android refused because it was busy, or `null`. */
    private var writeRetry: Job? = null

    /** How many times in a row Android refused the first pending write because it was busy. */
    private var busyRefusals = 0

    /** Ends the link when Android does not confirm the write in flight in time, or `null`. */
    private var writeWatchdog: Job? = null

    /** Whether the link is still being opened. */
    val isOpening: Boolean get() = !opened.isCompleted

    /** Receives the GATT callbacks on a Binder thread and forwards them to [scope]. */
    private val callback = object : BluetoothGattCallback() {
        override fun onConnectionStateChange(gatt: BluetoothGatt, status: Int, newState: Int) {
            scope.launch { connectionChanged(gatt, status, newState) }
        }

        override fun onServicesDiscovered(gatt: BluetoothGatt, status: Int) {
            scope.launch { servicesDiscovered(gatt, status) }
        }

        override fun onMtuChanged(gatt: BluetoothGatt, mtu: Int, status: Int) {
            scope.launch { mtuExchanged(gatt, mtu, status) }
        }

        override fun onDescriptorWrite(gatt: BluetoothGatt, descriptor: BluetoothGattDescriptor, status: Int) {
            val uuid = descriptor.uuid
            scope.launch { descriptorWritten(gatt, uuid, status) }
        }

        override fun onCharacteristicChanged(
            gatt: BluetoothGatt,
            characteristic: BluetoothGattCharacteristic,
            value: ByteArray,
        ) {
            val uuid = characteristic.uuid
            val copy = value.copyOf()
            scope.launch { received(gatt, uuid, copy) }
        }

        @Deprecated("Android calls it before Android 13 only. The other overload covers later versions.")
        @Suppress("DEPRECATION")
        override fun onCharacteristicChanged(gatt: BluetoothGatt, characteristic: BluetoothGattCharacteristic) {
            // From Android 13 the overload with the value is called instead. Guard against both.
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                return
            }
            val uuid = characteristic.uuid
            // The characteristic's value can change before the task runs, so copy it here.
            val copy = characteristic.value?.copyOf() ?: return
            scope.launch { received(gatt, uuid, copy) }
        }

        override fun onCharacteristicWrite(
            gatt: BluetoothGatt,
            characteristic: BluetoothGattCharacteristic,
            status: Int,
        ) {
            scope.launch { written(gatt, status) }
        }
    }

    /** Queues one command frame for the scale. See [ScaleLink.write]. */
    override suspend fun write(bytes: Bytes) {
        withContext(confined) { enqueue(bytes.toByteArray()) }
    }

    /** Closes the link, also for a cancelled caller. See [ScaleLink.close]. */
    override suspend fun close() {
        withContext(NonCancellable + confined) { end(this@AndroidBluetoothLink, AcaiaException.NotConnected()) }
    }

    // On the dispatcher of `scope` from here on.

    /**
     * Starts the connection. Android reports the result to the callback.
     *
     * @throws AcaiaException.ConnectionFailed when Android refuses to start it.
     */
    fun connect(context: Context, device: BluetoothDevice) {
        this.context = context
        this.device = device
        startAttempt()
    }

    /**
     * Makes one connection attempt.
     *
     * @throws AcaiaException.ConnectionFailed when Android refuses to start it.
     */
    private fun startAttempt() {
        attempts += 1
        Log.bluetooth.info("connecting to $address, attempt $attempts")
        val created = gattCall("connect") {
            device.connectGatt(context, false, callback, BluetoothDevice.TRANSPORT_LE)
        } ?: throw AcaiaException.ConnectionFailed()
        gatt = created
        armAttemptDeadline(created)
    }

    /**
     * Ends the attempt of [client] after [BluetoothProfile.ATTEMPT_TIMEOUT_MILLIS] unless its
     * connection has been made by then.
     */
    private fun armAttemptDeadline(client: BluetoothGatt) {
        attemptDeadline?.cancel()
        attemptDeadline = scope.launch {
            delay(BluetoothProfile.ATTEMPT_TIMEOUT_MILLIS)
            if (gatt === client && isOpening) {
                attemptFailed(AcaiaException.ConnectionTimedOut(), "the attempt took too long")
            }
        }
    }

    /**
     * Marks the link as closed. Called by the transport, which then calls [release].
     *
     * @param error The reason, reported to the caller that waits for the link to open.
     */
    fun finish(error: Throwable) {
        attemptDeadline?.cancel()
        attemptDeadline = null
        opened.completeExceptionally(error)
        writeCharacteristic = null
        awaitingMtu = null
        pendingWrites.clear()
        writeRetry?.cancel()
        writeRetry = null
        writeWatchdog?.cancel()
        writeWatchdog = null
        notifications.close()
    }

    /** Drops the connection and frees the GATT client. No callbacks arrive afterwards. */
    fun release() {
        val client = gatt ?: return
        gatt = null
        closeClient(client)
    }

    /** Drops the connection of one GATT client and frees it. */
    private fun closeClient(client: BluetoothGatt) {
        gattCall("disconnect") { client.disconnect() }
        gattCall("close") { client.close() }
    }

    /** Adds one command frame to the pending writes and sends it when Android accepts it. */
    private fun enqueue(bytes: ByteArray) {
        if (writeCharacteristic == null || gatt == null) {
            throw AcaiaException.NotConnected()
        }
        if (pendingWrites.size >= MAX_PENDING_WRITES) {
            Log.bluetooth.error("$address does not accept writes")
            throw AcaiaException.ConnectionLost()
        }
        pendingWrites.addLast(bytes)
        flushWrites()
    }

    /**
     * Sends the oldest pending write, unless one is in flight.
     *
     * The protocol uses Write Without Response. Android reports such a write to the callback too
     * once it has taken it, which is when the next one can be sent. A device that does not offer
     * Write Without Response is written to with a response instead.
     */
    private fun flushWrites() {
        val characteristic = writeCharacteristic ?: return
        val client = gatt ?: return
        val next = pendingWrites.firstOrNull() ?: return
        if (writeInFlight || writeRetry != null) {
            return
        }
        val withoutResponse = characteristic.properties and BluetoothGattCharacteristic.PROPERTY_WRITE_NO_RESPONSE != 0
        val type = if (withoutResponse) {
            BluetoothGattCharacteristic.WRITE_TYPE_NO_RESPONSE
        } else {
            BluetoothGattCharacteristic.WRITE_TYPE_DEFAULT
        }
        when (writeValue(client, characteristic, next, type)) {
            WriteOutcome.SENT -> {
                pendingWrites.removeFirst()
                busyRefusals = 0
                writeInFlight = true
                armWriteWatchdog(client)
            }
            WriteOutcome.BUSY -> retryWrite()
            WriteOutcome.REFUSED -> writeFailed("Android refused a write")
        }
    }

    /**
     * Sends the first pending write again shortly. Android refuses a write while its own queue is
     * busy; a link that stays busy for [MAX_BUSY_REFUSALS] retries ends.
     */
    private fun retryWrite() {
        busyRefusals += 1
        if (busyRefusals > MAX_BUSY_REFUSALS) {
            writeFailed("Android stayed busy and took no write")
            return
        }
        if (busyRefusals == 1) {
            Log.bluetooth.info("Android is busy with $address, retrying the write")
        }
        writeRetry = scope.launch {
            delay(WRITE_RETRY_DELAY_MILLIS)
            writeRetry = null
            flushWrites()
        }
    }

    /** Ends the link when Android does not confirm the write of [client] in time. */
    private fun armWriteWatchdog(client: BluetoothGatt) {
        writeWatchdog?.cancel()
        writeWatchdog = scope.launch {
            delay(WRITE_CALLBACK_TIMEOUT_MILLIS)
            if (gatt === client && writeInFlight) {
                writeFailed("Android did not confirm a write")
            }
        }
    }

    /** Ends an open link whose writes no longer reach the scale. */
    private fun writeFailed(reason: String) {
        Log.bluetooth.error("$reason to $address, ending the link")
        end(this, AcaiaException.ConnectionLost())
    }

    /**
     * Continues with service discovery once connected. When the connection drops, the link makes
     * another attempt while it is opening, and ends otherwise.
     */
    private fun connectionChanged(client: BluetoothGatt, status: Int, newState: Int) {
        if (gatt !== client) {
            return
        }
        if (newState == STATE_CONNECTED && status == BluetoothGatt.GATT_SUCCESS) {
            Log.bluetooth.info("connected to $address")
            // The deadline is for a connection that never comes up. Android discovers every
            // attribute of the scale, which takes several seconds on some models, so the rest of
            // the attempt has only the connection timeout as its limit.
            attemptDeadline?.cancel()
            attemptDeadline = null
            discoverServicesLater(client)
            return
        }
        val reason = "connection to $address ended, status $status, state $newState"
        if (isOpening) {
            attemptFailed(AcaiaException.ConnectionLost(), reason)
            return
        }
        Log.bluetooth.error(reason)
        end(this, AcaiaException.ConnectionLost())
    }

    /**
     * Discovers the services after [BluetoothProfile.discoveryDelayMillis]. Some phones report no
     * services when asked right after the connection is made.
     */
    private fun discoverServicesLater(client: BluetoothGatt) {
        val wait = BluetoothProfile.discoveryDelayMillis(isBonded(client.device))
        scope.launch {
            delay(wait)
            // The attempt can have ended in the meantime.
            if (gatt !== client || !isOpening) {
                return@launch
            }
            if (gattCall("discover services") { client.discoverServices() } != true) {
                attemptFailed(AcaiaException.ConnectionFailed(), "service discovery did not start")
            }
        }
    }

    /** Whether the phone is bonded with a device. `false` when the state cannot be read. */
    private fun isBonded(target: BluetoothDevice): Boolean =
        gattCall("read the bond state") { target.bondState == BluetoothDevice.BOND_BONDED } == true

    /** Turns notifications on for the service of the protocol that the scale offers. */
    private fun servicesDiscovered(client: BluetoothGatt, status: Int) {
        // Some phones report the services again. Only the first report of an opening attempt counts.
        if (gatt !== client || !isOpening || service != null) {
            return
        }
        val match = BluetoothProfile.service(client.services.map { it.uuid })
        val found = match?.let { client.getService(it.service) }
        val notify = match?.let { found?.getCharacteristic(it.notify) }
        val write = match?.let { found?.getCharacteristic(it.write) }
        if (match == null || notify == null || write == null) {
            val error = if (status == BluetoothGatt.GATT_SUCCESS) {
                AcaiaException.ServiceNotFound()
            } else {
                AcaiaException.ConnectionFailed()
            }
            attemptFailed(error, "no service of the protocol, status $status")
            return
        }
        Log.bluetooth.info("$address offers service ${match.service}")
        service = match
        writeCharacteristic = write
        exchangeMtu(client, notify)
    }

    /**
     * Asks for a larger ATT MTU, then enables notifications.
     *
     * A scale can send nothing until the MTU has been exchanged (section 2.3 of the Acaia Open
     * Protocol), and Android does not exchange it on its own. The size itself is not needed, so
     * the link goes on when Android refuses the request.
     */
    private fun exchangeMtu(client: BluetoothGatt, notify: BluetoothGattCharacteristic) {
        if (gattCall("request the MTU") { client.requestMtu(BluetoothProfile.MTU) } == true) {
            awaitingMtu = notify
            return
        }
        Log.bluetooth.error("Android refused the MTU request for $address")
        enableNotifications(client, notify)
    }

    /** Enables notifications once the MTU exchange has ended, whatever its result. */
    private fun mtuExchanged(client: BluetoothGatt, mtu: Int, status: Int) {
        val notify = awaitingMtu
        if (gatt !== client || notify == null || !isOpening) {
            return
        }
        awaitingMtu = null
        if (status == BluetoothGatt.GATT_SUCCESS) {
            Log.bluetooth.info("the MTU of $address is $mtu")
        } else {
            Log.bluetooth.error("the MTU exchange with $address failed, status $status")
        }
        enableNotifications(client, notify)
    }

    /** Enables notifications locally and on the scale, by writing its configuration descriptor. */
    private fun enableNotifications(client: BluetoothGatt, notify: BluetoothGattCharacteristic) {
        val descriptor = notify.getDescriptor(BluetoothProfile.clientCharacteristicConfiguration)
        val value = when {
            notify.properties and BluetoothGattCharacteristic.PROPERTY_NOTIFY != 0 ->
                BluetoothGattDescriptor.ENABLE_NOTIFICATION_VALUE
            notify.properties and BluetoothGattCharacteristic.PROPERTY_INDICATE != 0 ->
                BluetoothGattDescriptor.ENABLE_INDICATION_VALUE
            else -> null
        }
        if (descriptor == null || value == null) {
            fail(AcaiaException.ServiceNotFound(), "the characteristic does not notify")
            return
        }
        val enabled = gattCall("enable notifications") { client.setCharacteristicNotification(notify, true) } == true
        if (!enabled || !writeDescriptor(client, descriptor, value)) {
            attemptFailed(AcaiaException.ConnectionFailed(), "notifications could not be enabled")
        }
    }

    /** Reports the link as open once the scale has enabled notifications. */
    private fun descriptorWritten(client: BluetoothGatt, uuid: UUID, status: Int) {
        if (gatt !== client || uuid != BluetoothProfile.clientCharacteristicConfiguration || !isOpening) {
            return
        }
        if (status != BluetoothGatt.GATT_SUCCESS) {
            attemptFailed(AcaiaException.ConnectionFailed(), "enabling notifications failed, status $status")
            return
        }
        Log.bluetooth.info("link to $address is open")
        attemptDeadline?.cancel()
        attemptDeadline = null
        opened.complete(Unit)
    }

    /** Passes on the bytes of one notification. */
    private fun received(client: BluetoothGatt, uuid: UUID, value: ByteArray) {
        if (gatt !== client || uuid != service?.notify) {
            return
        }
        // The channel is unlimited, so sending fails only after the link closed. The bytes are
        // then of no use.
        notifications.trySend(value.toBytes())
    }

    /** Records the end of a write and sends the next one. */
    private fun written(client: BluetoothGatt, status: Int) {
        if (gatt !== client) {
            return
        }
        writeInFlight = false
        writeWatchdog?.cancel()
        writeWatchdog = null
        if (status != BluetoothGatt.GATT_SUCCESS) {
            writeFailed("a write failed with status $status")
            return
        }
        flushWrites()
    }

    /**
     * Ends a connection attempt that failed while the link was opening. Makes the next attempt
     * after [BluetoothProfile.CONNECT_RETRY_DELAY_MILLIS] when attempts remain, and closes the link
     * otherwise.
     */
    private fun attemptFailed(error: AcaiaException, reason: String) {
        val client = gatt ?: return
        if (!isOpening) {
            return
        }
        if (attempts >= BluetoothProfile.CONNECT_ATTEMPTS) {
            fail(error, reason)
            return
        }
        Log.bluetooth.error("attempt $attempts to connect to $address failed: $reason. Trying again")
        gatt = null
        service = null
        writeCharacteristic = null
        awaitingMtu = null
        attemptDeadline?.cancel()
        attemptDeadline = null
        closeClient(client)
        scope.launch {
            delay(BluetoothProfile.CONNECT_RETRY_DELAY_MILLIS)
            // The link can have ended in the meantime: timed out, cancelled, or Bluetooth off.
            if (!isOpening) {
                return@launch
            }
            try {
                startAttempt()
            } catch (refused: AcaiaException) {
                fail(refused, "the next connection attempt did not start")
            }
        }
    }

    /** Reports a failure while opening and asks the transport to close the link. */
    private fun fail(error: AcaiaException, reason: String) {
        Log.bluetooth.error("opening the link to $address failed: $reason")
        end(this, error)
    }

    /**
     * Writes a characteristic with the call of the Android version. Before Android 13, Android
     * does not say why it refused a write, so every refusal counts as busy.
     */
    @Suppress("DEPRECATION")
    private fun writeValue(
        client: BluetoothGatt,
        characteristic: BluetoothGattCharacteristic,
        value: ByteArray,
        type: Int,
    ): WriteOutcome = gattCall("write") {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            when (client.writeCharacteristic(characteristic, value, type)) {
                BluetoothStatusCodes.SUCCESS -> WriteOutcome.SENT
                BluetoothStatusCodes.ERROR_GATT_WRITE_REQUEST_BUSY -> WriteOutcome.BUSY
                else -> WriteOutcome.REFUSED
            }
        } else {
            characteristic.writeType = type
            characteristic.value = value
            if (client.writeCharacteristic(characteristic)) WriteOutcome.SENT else WriteOutcome.BUSY
        }
    } ?: WriteOutcome.REFUSED

    /** Writes a descriptor with the call of the Android version. */
    @Suppress("DEPRECATION")
    private fun writeDescriptor(client: BluetoothGatt, descriptor: BluetoothGattDescriptor, value: ByteArray): Boolean =
        gattCall("write descriptor") {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                client.writeDescriptor(descriptor, value) == BluetoothStatusCodes.SUCCESS
            } else {
                descriptor.value = value
                client.writeDescriptor(descriptor)
            }
        } == true

    /**
     * Runs a GATT call. A permission withdrawn while the app runs makes it fail.
     *
     * @return The result, or `null` when the call was refused for lack of permission. The refusal
     *   is logged, and the caller treats it as a failure.
     */
    private fun <T> gattCall(what: String, call: () -> T): T? = try {
        call()
    } catch (refused: SecurityException) {
        Log.bluetooth.error("$what on $address was refused", refused)
        null
    }

    /** What Android did with a write. */
    private enum class WriteOutcome {
        /** Android took the write and reports it to the callback. */
        SENT,

        /** Android is busy and may take the write shortly. */
        BUSY,

        /** Android will not take the write, for example because a permission was withdrawn. */
        REFUSED,
    }

    private companion object {
        /** The most writes that can wait for Android to accept them. */
        const val MAX_PENDING_WRITES = 32

        /** How long to wait before retrying a write that Android refused, in milliseconds. */
        const val WRITE_RETRY_DELAY_MILLIS = 10L

        /** How many busy refusals in a row end the link: one second of retries. */
        const val MAX_BUSY_REFUSALS = 100

        /** The longest time to wait for Android to confirm a write, in milliseconds. */
        const val WRITE_CALLBACK_TIMEOUT_MILLIS = 2_000L
    }
}
