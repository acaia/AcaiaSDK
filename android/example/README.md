# Acaia Example for Android

A small Jetpack Compose app that uses the Acaia SDK. Each step of working with a scale has its own control, so that you can see what each SDK call does:

1. **Scan** starts a scan. The button turns into **Stop**, which ends the scan. The scales found stay in the list.
2. **Connect** connects to a scale. The list shows the state of each scale: not connected, connecting, or connected.
3. **Open** shows the screen of a connected scale.
4. **Disconnect** ends the connection. It is on the list and on the scale screen.

A scale stays connected when you leave its screen. It disconnects only when you press **Disconnect** or when the link drops.

The app has two screens:

- **Scan**: the choice between **Bluetooth** and **Simulated**, the scan button, and the list of scales with their connection state.
- **Scale**: shows the weight, the timer, the battery level, and the status, and has buttons for tare, for the timer, and for reading the status. The timer buttons are disabled on a scale without a timer. The app connects with the weight every 0.1 seconds, the timer every 0.2 seconds, and the battery level every 20 seconds. **Weight every** and **Timer every** change the first two. Below them, a raw data log lists every packet the app writes to the scale (TX) and every packet the scale sends (RX), as hexadecimal bytes. In landscape, the log is beside the readings.

The state of the scale screen lasts as long as the connection, so a rotation keeps the log and the intervals. The screen collects the readings only while it is visible.

### Raw data log

The log is the quickest way to see the [Acaia Open Protocol](../../protocol/) at work. It starts with the connection sequence: the identify command and the notification request, after a heartbeat when the name of the scale begins with `PROCHBT`. Press **Tare** or a timer button and the command frame appears as a TX line, followed by RX lines that show the result.

**Pause** freezes the log so that it can be read, and **Clear** empties it. The log keeps the newest 300 lines.

The data comes from `AcaiaScale.rawPackets`. The flow is for reading only: the SDK has no way to send bytes of your own.

## Run it

Open the `android` directory in Android Studio, select the `example` run configuration and a device or an emulator, and run. Or, from the command line:

```sh
cd android
./gradlew :example:installDebug
```

The app needs Android 8.0 (API level 26) or later.

### Without a scale

Select **Simulated** on the scan screen and press **Scan**. The SDK contains a simulated Onyx that needs no hardware and no permission. Its load rises and holds in a repeating cycle, and it answers the tare, timer, and status request commands and follows the weight interval. Like Onyx, it sends the timer with every weight.

The Android emulator has no Bluetooth, so the app selects **Simulated** there at launch.

### With a scale

Run the app on a device with Bluetooth Low Energy. Select **Bluetooth** on the scan screen and press **Scan**.

When a scan cannot run, the scan screen explains why and offers the fix: it asks to turn on Bluetooth, asks for the permissions again, or opens the location or app settings. When you come back, the scan starts again. Before Android 12, a scan also needs the location setting of the device to be on.

## Where to look

| File | Content |
| --- | --- |
| `src/main/kotlin/co/acaia/sdk/example/ScanViewModel.kt` | `AcaiaCentral`: scanning, connecting, keeping the connections, and following their state. |
| `src/main/kotlin/co/acaia/sdk/example/ScaleViewModel.kt` | `AcaiaScale`: collecting the update flows, sending commands, and logging the raw packets. |
| `src/main/kotlin/co/acaia/sdk/example/BluetoothPrompts.kt` | Asking for the permissions, and for Bluetooth and location to be switched on. |
| `src/main/kotlin/co/acaia/sdk/example/ScanScreen.kt`, `ScaleScreen.kt` | The Compose screens. |
| `src/main/kotlin/co/acaia/sdk/example/MainActivity.kt` | The activity, and the intent extras below. |
| `src/androidTest/kotlin/co/acaia/sdk/example/ExampleFlowTest.kt` | An instrumented test that walks through the steps with the simulated scale. |

## Tests

The instrumented test presses the buttons of the app with the simulated scale. It needs a running emulator or a connected device:

```sh
cd android
./gradlew :example:connectedDebugAndroidTest
```

## Intent extras

For demonstrations and screenshots, the app can do the steps by itself:

| Extra | Effect |
| --- | --- |
| `auto_connect` | Starts a scan and connects to the first scale found. |
| `auto_open` | With `auto_connect`, also opens the scale screen. |

```sh
adb shell am start -n co.acaia.sdk.example/.MainActivity --ez auto_connect true --ez auto_open true
```
