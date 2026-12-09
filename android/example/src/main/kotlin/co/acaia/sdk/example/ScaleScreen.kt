package co.acaia.sdk.example

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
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
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.launch
import java.util.Locale

/** The green of a settled weight and of received packets. */
private val Green = Color(0xFF34A853)

/** The orange of a weight that is still changing. */
private val Orange = Color(0xFFFF9800)

/**
 * The screen for one connected scale: weight, timer, battery level, status, the intervals, the
 * commands, and the raw data log.
 *
 * Closing the screen does not disconnect the scale. The Disconnect button does. In landscape, the
 * log moves to a second column, the readings scroll, and Tare stays in view.
 *
 * @param model The state of the screen.
 * @param onBack Closes the screen.
 * @param onDisconnect Disconnects the scale and closes the screen.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ScaleScreen(model: ScaleViewModel, onBack: () -> Unit, onDisconnect: () -> Unit) {
    val scope = rememberCoroutineScope()
    ObserveScale(model)
    Scaffold(
        topBar = {
            TopAppBar(
                title = { Text(model.name) },
                navigationIcon = {
                    IconButton(onClick = onBack) { Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = "Back") }
                },
                actions = {
                    TextButton(onClick = onDisconnect) { Text("Disconnect", color = MaterialTheme.colorScheme.error) }
                },
            )
        },
    ) { padding ->
        BoxWithConstraints(Modifier.fillMaxSize().padding(padding).padding(horizontal = 16.dp, vertical = 8.dp)) {
            if (maxWidth > maxHeight) {
                Row(horizontalArrangement = Arrangement.spacedBy(16.dp)) {
                    Column(Modifier.weight(1f).fillMaxHeight(), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        // The readings scroll when the screen is too short. Tare stays in view below them.
                        Column(
                            modifier = Modifier.weight(1f).verticalScroll(rememberScrollState()),
                            verticalArrangement = Arrangement.spacedBy(12.dp),
                        ) { Readings(model, scope) }
                        Commands(model, scope)
                    }
                    Column(Modifier.weight(1f).fillMaxHeight()) { RawDataLog(model) }
                }
            } else {
                Column(Modifier.fillMaxSize(), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                    Readings(model, scope)
                    RawDataLog(model)
                    Commands(model, scope)
                }
            }
        }
    }
    if (model.connectionWasLost) {
        AlertDialog(
            onDismissRequest = onBack,
            confirmButton = { TextButton(onClick = onBack) { Text("OK") } },
            title = { Text("Disconnected") },
            text = { Text("The connection to the scale was lost.") },
        )
    }
}

/**
 * Collects the readings of the scale while the screen is visible. In the background the app
 * stops collecting, and when it returns each reading starts again with its latest value.
 */
@Composable
private fun ObserveScale(model: ScaleViewModel) {
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    LaunchedEffect(model, lifecycle) {
        lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) { model.observeReadings() }
    }
}

/** The readings and their controls: weight, timer, status, and intervals. */
@Composable
private fun Readings(model: ScaleViewModel, scope: CoroutineScope) {
    WeightSection(model)
    HorizontalDivider()
    TimerSection(model, scope)
    StatusSection(model, scope)
    IntervalSection(model, scope)
}

/** The last command error and the Tare button. */
@Composable
private fun Commands(model: ScaleViewModel, scope: CoroutineScope) {
    model.errorMessage?.let { Text(it, color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.bodySmall) }
    Button(onClick = { scope.launch { model.tare() } }, modifier = Modifier.fillMaxWidth()) { Text("Tare") }
}

/** The weight, its unit, whether it has settled, and the battery level. */
@Composable
private fun WeightSection(model: ScaleViewModel) {
    Column(Modifier.fillMaxWidth(), horizontalAlignment = Alignment.CenterHorizontally) {
        Row(verticalAlignment = Alignment.Bottom) {
            Text(model.weightText, fontSize = 64.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
            Spacer(Modifier.width(6.dp))
            Text(model.unitText, fontSize = 28.sp, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        Row(horizontalArrangement = Arrangement.spacedBy(16.dp)) {
            val (stability, color) = when (model.weight?.isStable) {
                true -> "Stable" to Green
                false -> "Measuring" to Orange
                null -> "Waiting for the scale" to MaterialTheme.colorScheme.onSurfaceVariant
            }
            Text(stability, color = color, style = MaterialTheme.typography.bodyMedium)
            model.battery?.let {
                Text("Battery $it%", color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.bodyMedium)
            }
        }
    }
}

/** The timer and its three commands. */
@Composable
private fun TimerSection(model: ScaleViewModel, scope: CoroutineScope) {
    Column(Modifier.fillMaxWidth(), horizontalAlignment = Alignment.CenterHorizontally) {
        Text(model.timerText, fontSize = 36.sp, fontWeight = FontWeight.Medium)
        Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            TimerButton("Start", model.canStartTimer) { scope.launch { model.startTimer() } }
            TimerButton("Stop", model.canStopTimer) { scope.launch { model.stopTimer() } }
            TimerButton("Reset", model.canResetTimer) { scope.launch { model.resetTimer() } }
        }
    }
}

/** One timer command. */
@Composable
private fun TimerButton(title: String, isEnabled: Boolean, onClick: () -> Unit) {
    OutlinedButton(onClick = onClick, enabled = isEnabled) { Text(title) }
}

/** The latest status of the scale, and the command that asks for a new one. */
@Composable
private fun StatusSection(model: ScaleViewModel, scope: CoroutineScope) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        Text(model.statusText, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.weight(1f))
        TextButton(onClick = { scope.launch { model.requestStatus() } }) { Text("Read status") }
    }
}

/** How often the scale reports the weight and the timer, and the command that changes it. */
@Composable
private fun IntervalSection(model: ScaleViewModel, scope: CoroutineScope) {
    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
        IntervalPicker("Weight every", "weight", model.intervals.weight) { seconds ->
            scope.launch { model.setIntervals(model.intervals.copy(weight = seconds)) }
        }
        IntervalPicker("Timer every", "timer", model.intervals.timer) { seconds ->
            scope.launch { model.setIntervals(model.intervals.copy(timer = seconds)) }
        }
    }
}

/**
 * One row of interval choices. A choice sends all the intervals with this one changed.
 *
 * @param tag The prefix of the test tag of each choice, such as `weight-0.5`.
 */
@Composable
private fun IntervalPicker(title: String, tag: String, selected: Double, onSelect: (Double) -> Unit) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        Text(title, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.width(96.dp))
        SingleChoiceSegmentedButtonRow(Modifier.weight(1f)) {
            val choices = ScaleViewModel.INTERVAL_CHOICES
            choices.forEachIndexed { index, seconds ->
                val label = intervalLabel(seconds)
                SegmentedButton(
                    selected = seconds == selected,
                    onClick = { onSelect(seconds) },
                    shape = SegmentedButtonDefaults.itemShape(index, choices.size),
                    icon = {},
                    modifier = Modifier.testTag("$tag-${label.removeSuffix(" s")}"),
                ) { Text(label, style = MaterialTheme.typography.labelSmall) }
            }
        }
    }
}

/** The label of an interval choice, such as `0.5 s`. */
private fun intervalLabel(seconds: Double): String = String.format(Locale.ROOT, "%.1f s", seconds)

/**
 * The raw data log: every packet written to the scale (TX) and received from it (RX), as
 * hexadecimal bytes. It follows the newest line unless it is paused.
 */
@Composable
private fun ColumnScope.RawDataLog(model: ScaleViewModel) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        Text("Raw data", style = MaterialTheme.typography.titleSmall, modifier = Modifier.weight(1f))
        TextButton(onClick = { model.isLogPaused = !model.isLogPaused }) { Text(if (model.isLogPaused) "Resume" else "Pause") }
        TextButton(onClick = model::clearLog) { Text("Clear") }
    }
    val listState = rememberLazyListState()
    val newest = model.log.lastOrNull()?.id
    LaunchedEffect(newest) {
        if (model.log.isNotEmpty()) {
            listState.scrollToItem(model.log.lastIndex)
        }
    }
    SelectionContainer(Modifier.weight(1f).fillMaxWidth()) {
        LazyColumn(
            state = listState,
            modifier = Modifier
                .background(MaterialTheme.colorScheme.surfaceVariant, RoundedCornerShape(10.dp))
                .padding(8.dp),
        ) {
            items(model.log, key = { it.id }) { RawDataLine(it) }
        }
    }
}

/** The text style of the raw data log: small, monospaced, and tightly spaced. */
private val LogStyle = TextStyle(fontFamily = FontFamily.Monospace, fontSize = 10.sp, lineHeight = 13.sp, letterSpacing = 0.sp)

/** One line of the raw data log: time, direction, and bytes. */
@Composable
private fun RawDataLine(line: LoggedPacket) {
    Row(horizontalArrangement = Arrangement.spacedBy(6.dp), modifier = Modifier.padding(vertical = 1.dp)) {
        Text(line.time, style = LogStyle, color = MaterialTheme.colorScheme.onSurfaceVariant)
        Text(
            if (line.isSent) "TX" else "RX",
            style = LogStyle,
            fontWeight = FontWeight.Bold,
            color = if (line.isSent) MaterialTheme.colorScheme.primary else Green,
        )
        Text(line.hex, style = LogStyle)
    }
}
