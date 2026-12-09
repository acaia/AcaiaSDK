package co.acaia.sdk.example

import android.Manifest
import android.bluetooth.BluetoothAdapter
import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.provider.Settings
import android.util.Log
import androidx.activity.compose.LocalActivity
import androidx.activity.compose.ManagedActivityResultLauncher
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.ActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.runtime.Composable
import androidx.compose.ui.platform.LocalContext
import co.acaia.sdk.AcaiaCentral
import co.acaia.sdk.AcaiaException.BluetoothIssue

/**
 * What the scan screen offers when a scan cannot run: why, and a button that leads to the fix.
 *
 * @property explanation Shown under the error, or `null` when the error says enough.
 * @property actionLabel The label of the button.
 * @property action Opens the place where the user can fix the issue.
 */
data class IssueFix(val explanation: String?, val actionLabel: String, val action: () -> Unit)

/**
 * Returns the action of the Scan button. Scanning for real scales needs runtime permissions,
 * which it asks for first. When they are refused, the scan reports the error, and
 * [rememberIssueFix] offers a way to allow them.
 */
@Composable
fun rememberScanWithPermissions(model: ScanViewModel): () -> Unit {
    val context = LocalContext.current
    val launcher = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) {
        model.startScan()
    }
    return {
        val missing = missingPermissions(context)
        if (model.source == ScanViewModel.Source.BLUETOOTH && missing.isNotEmpty()) {
            launcher.launch(missing.toTypedArray())
        } else {
            model.startScan()
        }
    }
}

/**
 * Returns how the user can fix the issue that stopped the last scan, or `null` when there is
 * none or the app cannot help. When the user comes back, the scan starts again.
 */
@Composable
fun rememberIssueFix(model: ScanViewModel): IssueFix? {
    val context = LocalContext.current
    val activity = LocalActivity.current
    val settings = rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) {
        model.startScan()
    }
    val permissions = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) {
        model.startScan()
    }
    val open = { intent: Intent -> settings.launchOrReport(intent, model) }
    return when (model.scanIssue) {
        null, BluetoothIssue.UNSUPPORTED -> null
        BluetoothIssue.POWERED_OFF -> IssueFix(null, "Turn on Bluetooth") { open(enableBluetoothIntent(context)) }
        BluetoothIssue.LOCATION_OFF -> IssueFix(
            "Android 11 and earlier find Bluetooth devices only while location services are on.",
            "Location settings",
        ) { open(Intent(Settings.ACTION_LOCATION_SOURCE_SETTINGS)) }
        BluetoothIssue.UNAUTHORIZED -> {
            val missing = missingPermissions(context)
            // Android shows the request again only while it suggests a rationale. After that, only
            // the app settings can grant the permission.
            if (activity != null && missing.any { activity.shouldShowRequestPermissionRationale(it) }) {
                IssueFix(permissionExplanation(), "Allow") { permissions.launch(missing.toTypedArray()) }
            } else {
                IssueFix("${permissionExplanation()} Allow it in the app settings.", "App settings") {
                    open(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", context.packageName, null)))
                }
            }
        }
    }
}

/** The permissions the SDK needs on this device that the app does not have yet. */
private fun missingPermissions(context: Context): List<String> =
    AcaiaCentral.requiredPermissions.filter { context.checkSelfPermission(it) != PackageManager.PERMISSION_GRANTED }

/** Why the app asks for a permission. Before Android 12, scanning needs the location permission. */
private fun permissionExplanation(): String =
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
        "Finding and connecting to scales needs the Nearby devices permission."
    } else {
        "On Android 11 and earlier, finding Bluetooth devices needs the location permission. " +
            "The app does not use your location."
    }

/**
 * The request to turn Bluetooth on. From Android 12 it needs the connect permission, which a
 * scan that found Bluetooth off already has. Without it, the Bluetooth settings open instead.
 */
private fun enableBluetoothIntent(context: Context): Intent =
    if (Build.VERSION.SDK_INT < Build.VERSION_CODES.S ||
        context.checkSelfPermission(Manifest.permission.BLUETOOTH_CONNECT) == PackageManager.PERMISSION_GRANTED
    ) {
        Intent(BluetoothAdapter.ACTION_REQUEST_ENABLE)
    } else {
        Intent(Settings.ACTION_BLUETOOTH_SETTINGS)
    }

/** Opens a screen of the system, and reports it when this device has none for the intent. */
private fun ManagedActivityResultLauncher<Intent, ActivityResult>.launchOrReport(intent: Intent, model: ScanViewModel) {
    try {
        launch(intent)
    } catch (missing: ActivityNotFoundException) {
        Log.w("AcaiaExample", "no activity for ${intent.action}", missing)
        model.showError("This device has no settings screen for this. Open the system settings instead.")
    }
}
