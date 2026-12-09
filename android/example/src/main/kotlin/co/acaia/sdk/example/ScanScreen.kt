package co.acaia.sdk.example

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Card
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import co.acaia.sdk.DiscoveredScale
import co.acaia.sdk.example.ScanViewModel.ConnectionStatus

/**
 * The first screen. Each step has its own control: Scan and Stop, Connect, Open, and Disconnect.
 * The list shows the connection state of every scale.
 *
 * @param model The state of the screen.
 * @param onScan Called when the user presses Scan. The caller asks for permissions first when needed.
 * @param issueFix How the user can fix the issue that stopped the last scan, or `null`.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ScanScreen(model: ScanViewModel, onScan: () -> Unit, issueFix: IssueFix?) {
    Scaffold(topBar = { TopAppBar(title = { Text("Acaia Scales") }) }) { padding ->
        LazyColumn(
            modifier = Modifier.fillMaxSize().padding(padding),
            contentPadding = PaddingValues(16.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            item { SourcePicker(model) }
            item { ScanButton(model.isScanning) { if (model.isScanning) model.stopScan() else onScan() } }
            item { Text("Scales", style = MaterialTheme.typography.titleMedium) }
            if (model.scales.isEmpty()) {
                item {
                    Text(
                        if (model.isScanning) "Scanning…" else "Press Scan to look for scales.",
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }
            }
            items(model.scales, key = { it.id }) { scale ->
                ScaleRow(
                    scale = scale,
                    status = model.status(scale),
                    connect = { model.connect(scale) },
                    open = { model.open(scale) },
                    disconnect = { model.disconnect(scale.id) },
                )
            }
            model.errorMessage?.let { message ->
                item { Text(message, color = MaterialTheme.colorScheme.error) }
                issueFix?.let { fix -> item { IssueFixRow(fix) } }
            }
        }
    }
}

/** Why a scan could not run, and the button that leads to the fix. */
@Composable
private fun IssueFixRow(fix: IssueFix) {
    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
        fix.explanation?.let {
            Text(it, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        OutlinedButton(onClick = fix.action) { Text(fix.actionLabel) }
    }
}

/** The choice between real scales and the simulated one. */
@Composable
private fun SourcePicker(model: ScanViewModel) {
    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
        SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
            val sources = ScanViewModel.Source.entries
            sources.forEachIndexed { index, source ->
                SegmentedButton(
                    selected = model.source == source,
                    onClick = { model.selectSource(source) },
                    shape = SegmentedButtonDefaults.itemShape(index, sources.size),
                ) { Text(source.label) }
            }
        }
        Text(
            if (model.source == ScanViewModel.Source.SIMULATED) {
                "A simulated Onyx that is built into the SDK. No hardware is needed."
            } else {
                "Real scales in range. Wake the scale if it does not appear."
            },
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
    }
}

/** The button that starts and stops the scan. */
@Composable
private fun ScanButton(isScanning: Boolean, onClick: () -> Unit) {
    val colors = if (isScanning) {
        ButtonDefaults.buttonColors(containerColor = MaterialTheme.colorScheme.error)
    } else {
        ButtonDefaults.buttonColors()
    }
    Button(onClick = onClick, colors = colors, modifier = Modifier.fillMaxWidth()) {
        Text(if (isScanning) "Stop" else "Scan")
        if (isScanning) {
            Spacer(Modifier.width(12.dp))
            CircularProgressIndicator(
                modifier = Modifier.size(16.dp),
                color = MaterialTheme.colorScheme.onError,
                strokeWidth = 2.dp,
            )
        }
    }
}

/** One scale in the list: its name, its connection state, and the controls for the next step. */
@Composable
private fun ScaleRow(
    scale: DiscoveredScale,
    status: ConnectionStatus,
    connect: () -> Unit,
    open: () -> Unit,
    disconnect: () -> Unit,
) {
    Card(Modifier.fillMaxWidth()) {
        Column(Modifier.padding(12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(scale.name, style = MaterialTheme.typography.titleMedium, modifier = Modifier.weight(1f))
                StatusLabel(status)
            }
            Row(verticalAlignment = Alignment.CenterVertically) {
                scale.rssi?.let {
                    Text("$it dBm", style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
                Spacer(Modifier.weight(1f))
                when (status) {
                    ConnectionStatus.DISCONNECTED -> OutlinedButton(onClick = connect) { Text("Connect") }
                    ConnectionStatus.CONNECTING -> CircularProgressIndicator(Modifier.size(24.dp), strokeWidth = 2.dp)
                    ConnectionStatus.CONNECTED -> {
                        OutlinedButton(onClick = open) { Text("Open") }
                        TextButton(onClick = disconnect) { Text("Disconnect", color = MaterialTheme.colorScheme.error) }
                    }
                }
            }
        }
    }
}

/** The connection state as a coloured dot and a word. */
@Composable
private fun StatusLabel(status: ConnectionStatus) {
    val (text, color) = when (status) {
        ConnectionStatus.DISCONNECTED -> "Not connected" to Color.Gray
        ConnectionStatus.CONNECTING -> "Connecting…" to Color(0xFFFF9800)
        ConnectionStatus.CONNECTED -> "Connected" to Color(0xFF34A853)
    }
    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
        Box(Modifier.size(8.dp).background(color, CircleShape))
        Text(text, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
}
