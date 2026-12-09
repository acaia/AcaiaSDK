package co.acaia.sdk.transport

import android.Manifest
import android.annotation.SuppressLint
import android.bluetooth.BluetoothAdapter
import android.bluetooth.BluetoothManager
import android.content.Context
import android.content.pm.PackageManager
import android.location.LocationManager
import android.os.Build
import co.acaia.sdk.AcaiaException
import co.acaia.sdk.AcaiaException.BluetoothIssue

/** Decides whether Bluetooth can be used: the hardware, the permissions, and the adapter state. */
internal object BluetoothAccess {
    /**
     * The runtime permissions that scanning for and connecting to scales needs.
     *
     * @param sdk The API level of the device.
     * @return From Android 12 (API 31), the permissions to scan and to connect. Before, the location
     *   permission, which scanning needs there.
     */
    @SuppressLint("InlinedApi") // The names of the newer permissions are used from API 31 only.
    fun requiredPermissions(sdk: Int = Build.VERSION.SDK_INT): List<String> =
        if (sdk >= Build.VERSION_CODES.S) {
            listOf(Manifest.permission.BLUETOOTH_SCAN, Manifest.permission.BLUETOOTH_CONNECT)
        } else {
            listOf(Manifest.permission.ACCESS_FINE_LOCATION)
        }

    /** Whether the application holds every permission of [requiredPermissions]. */
    fun hasPermissions(context: Context): Boolean = requiredPermissions().all {
        context.checkSelfPermission(it) == PackageManager.PERMISSION_GRANTED
    }

    /**
     * Returns the adapter when Bluetooth can be used now.
     *
     * @throws AcaiaException.BluetoothUnavailable with [BluetoothIssue.UNSUPPORTED] when the device
     *   has no Bluetooth Low Energy, [BluetoothIssue.UNAUTHORIZED] when a permission is missing,
     *   and [BluetoothIssue.POWERED_OFF] when Bluetooth is switched off.
     */
    fun adapter(context: Context): BluetoothAdapter {
        val adapter = context.getSystemService(BluetoothManager::class.java)?.adapter
        if (adapter == null || !context.packageManager.hasSystemFeature(PackageManager.FEATURE_BLUETOOTH_LE)) {
            throw AcaiaException.BluetoothUnavailable(BluetoothIssue.UNSUPPORTED)
        }
        if (!hasPermissions(context)) {
            throw AcaiaException.BluetoothUnavailable(BluetoothIssue.UNAUTHORIZED)
        }
        if (!adapter.isEnabled) {
            throw AcaiaException.BluetoothUnavailable(BluetoothIssue.POWERED_OFF)
        }
        return adapter
    }

    /**
     * Whether scanning needs location services to be on.
     *
     * @param sdk The API level of the device.
     * @return `true` before Android 12 (API 31): a scan there finds nothing while location services
     *   are off, and reports no error.
     */
    fun scanNeedsLocation(sdk: Int = Build.VERSION.SDK_INT): Boolean = sdk < Build.VERSION_CODES.S

    /**
     * Checks that a scan can find devices.
     *
     * @throws AcaiaException.BluetoothUnavailable with [BluetoothIssue.LOCATION_OFF] when location
     *   services are off on a version of Android whose scans need them.
     */
    fun checkLocationForScan(context: Context) {
        if (scanNeedsLocation() && !isLocationEnabled(context)) {
            throw AcaiaException.BluetoothUnavailable(BluetoothIssue.LOCATION_OFF)
        }
    }

    /** Whether location services are on. */
    @Suppress("DEPRECATION")
    private fun isLocationEnabled(context: Context): Boolean {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            return context.getSystemService(LocationManager::class.java)?.isLocationEnabled ?: true
        }
        val mode = android.provider.Settings.Secure.getInt(
            context.contentResolver,
            android.provider.Settings.Secure.LOCATION_MODE,
            android.provider.Settings.Secure.LOCATION_MODE_OFF,
        )
        return mode != android.provider.Settings.Secure.LOCATION_MODE_OFF
    }
}
