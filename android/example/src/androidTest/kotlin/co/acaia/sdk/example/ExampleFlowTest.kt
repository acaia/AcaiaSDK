package co.acaia.sdk.example

import android.content.pm.ActivityInfo
import android.content.res.Configuration
import androidx.compose.ui.test.ExperimentalTestApi
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsSelected
import androidx.compose.ui.test.hasContentDescription
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.isEnabled
import androidx.compose.ui.test.isSelected
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.test.ext.junit.runners.AndroidJUnit4
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith

/**
 * Walks through the example app with the simulated scale, one step at a time, the way a user
 * would: scan, stop, connect, open, go back, and disconnect. In the emulator the app starts with
 * the simulated scale, so no hardware and no permission is needed.
 */
@OptIn(ExperimentalTestApi::class)
@RunWith(AndroidJUnit4::class)
class ExampleFlowTest {
    /** Launches the app. */
    @get:Rule
    val compose = createAndroidComposeRule<MainActivity>()

    /** Waits until a node that matches exists. */
    private fun waitFor(matcher: SemanticsMatcher) {
        compose.waitUntilAtLeastOneExists(matcher, TIMEOUT)
    }

    /** Waits until the node with this text exists. */
    private fun waitForText(text: String) = waitFor(hasText(text))

    /** Whether a node with this text exists now. */
    private fun exists(text: String): Boolean =
        compose.onAllNodes(hasText(text)).fetchSemanticsNodes().isNotEmpty()

    /** Presses the node with this text. */
    private fun press(text: String) {
        compose.onNodeWithText(text).performClick()
    }

    /** The app starts with the simulated scale in the emulator. */
    @Test
    fun emulatorStartsWithTheSimulatedScale() {
        waitForText("A simulated Onyx that is built into the SDK. No hardware is needed.")
    }

    /** Scanning starts and stops only when the user asks, and the results stay after a stop. */
    @Test
    fun scanStartsAndStopsOnRequest() {
        waitForText("Press Scan to look for scales.")
        assertEquals("nothing is found before the user scans", false, exists(SCALE_NAME))

        press("Scan")
        waitForText("Stop")
        waitForText(SCALE_NAME)
        waitForText("Not connected")

        press("Stop")
        waitForText("Scan")
        assertEquals("the results stay after the scan stops", true, exists(SCALE_NAME))
    }

    /** A scale stays connected when its screen closes, and the list shows the connection state. */
    @Test
    fun connectionSurvivesLeavingTheScaleScreen() {
        press("Scan")
        waitForText("Connect")
        press("Stop")

        press("Connect")
        waitForText("Connected")
        assertEquals("connecting does not open the scale screen", false, exists("Tare"))

        press("Open")
        waitForText("Tare")
        waitForText("Raw data")
        waitForText("Status: battery 87 %")
        press("Read status")
        compose.onNodeWithTag("timer-0.2").assertIsSelected()
        compose.onNodeWithTag("weight-0.5").performClick()
        // The choice shows once the command is sent, which the test cannot see as idle work.
        waitFor(hasTestTag("weight-0.5") and isSelected())
        compose.onNodeWithTag("timer-0.2").assertIsSelected()
        assertEquals(false, exists("The scale is not connected."))
        press("Start")
        waitFor(hasText("Stop") and isEnabled())

        compose.onNode(hasContentDescription("Back")).performClick()
        waitForText("Open")
        assertEquals("going back does not disconnect", true, exists("Connected"))

        press("Open")
        waitForText("Tare")
        waitFor(hasText("Stop") and isEnabled())
        compose.onNode(hasContentDescription("Back")).performClick()

        waitForText("Disconnect")
        press("Disconnect")
        waitForText("Not connected")
        waitForText("Connect")
    }

    /** The Disconnect button on the scale screen disconnects and returns to the list. */
    @Test
    fun disconnectFromTheScaleScreen() {
        press("Scan")
        waitForText("Connect")
        press("Connect")
        waitForText("Open")
        press("Open")
        waitForText("Tare")
        waitFor(hasTestTag("weight-0.1"))

        press("Disconnect")
        waitForText("Not connected")
        assertEquals(false, exists("Tare"))
    }

    /**
     * The screen of a scale keeps its state when the activity is recreated for a rotation, and in
     * landscape every control is on screen.
     */
    @Test
    fun scaleScreenSurvivesRotation() {
        press("Scan")
        waitForText("Connect")
        press("Connect")
        waitForText("Open")
        press("Open")
        waitForText("Tare")
        compose.onNodeWithTag("weight-0.5").performClick()
        waitFor(hasTestTag("weight-0.5") and isSelected())
        press("Pause")
        waitForText("Resume")

        compose.activityRule.scenario.onActivity {
            it.requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_LANDSCAPE
        }
        compose.waitUntil(TIMEOUT) {
            compose.activity.resources.configuration.orientation == Configuration.ORIENTATION_LANDSCAPE
        }
        waitForText("Tare")
        compose.onNodeWithTag("weight-0.5").assertIsSelected()
        compose.onNodeWithText("Resume").assertIsDisplayed()
        compose.onNodeWithText("Tare").assertIsDisplayed()
        waitForText("Status: battery 87 %")

        press("Disconnect")
        waitForText("Not connected")
    }

    private companion object {
        /** The longest time to wait for the app to react, in milliseconds. */
        const val TIMEOUT = 10_000L

        /** The name of the simulated scale. */
        const val SCALE_NAME = "ACAIAM-O SIMULATED"
    }
}
