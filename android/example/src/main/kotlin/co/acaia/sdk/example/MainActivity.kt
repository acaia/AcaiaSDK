package co.acaia.sdk.example

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.BackHandler
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.viewModels
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable

/**
 * The only activity. It shows the scan screen, or the screen of the scale that is open.
 *
 * Two boolean intent extras run a demonstration: [EXTRA_AUTO_CONNECT] scans and connects to the
 * first scale found, and [EXTRA_AUTO_OPEN] also opens its screen.
 */
class MainActivity : ComponentActivity() {
    /** The state of the app. It owns the connections and survives configuration changes. */
    private val scanModel: ScanViewModel by viewModels()

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        if (savedInstanceState == null) {
            scanModel.runLaunchOptions(
                connect = intent.getBooleanExtra(EXTRA_AUTO_CONNECT, false),
                open = intent.getBooleanExtra(EXTRA_AUTO_OPEN, false),
            )
        }
        setContent {
            MaterialTheme(colorScheme = if (isSystemInDarkTheme()) darkColorScheme() else lightColorScheme()) {
                ExampleApp(scanModel)
            }
        }
    }

    companion object {
        /** Scan and connect to the first scale found. */
        const val EXTRA_AUTO_CONNECT: String = "auto_connect"

        /** After [EXTRA_AUTO_CONNECT], also open the screen of the scale. */
        const val EXTRA_AUTO_OPEN: String = "auto_open"
    }
}

/** Shows the screen of the open scale, or the scan screen. */
@Composable
private fun ExampleApp(model: ScanViewModel) {
    val opened = model.opened
    if (opened == null) {
        ScanScreen(model, onScan = rememberScanWithPermissions(model), issueFix = rememberIssueFix(model))
    } else {
        BackHandler(onBack = model::closeScale)
        ScaleScreen(opened, onBack = model::closeScale, onDisconnect = { model.disconnect(opened.id) })
    }
}
