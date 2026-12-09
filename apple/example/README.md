# Acaia Example for iOS and macOS

A small SwiftUI app that uses the Acaia SDK. The same app runs on iPhone, iPad, and Mac. Each step of working with a scale has its own control, so that you can see what each SDK call does:

1. **Scan** starts a scan. The button turns into **Stop**, which ends the scan. The scales found stay in the list.
2. **Connect** connects to a scale. The list shows the state of each scale: not connected, connecting, or connected.
3. **Open** shows the screen of a connected scale.
4. **Disconnect** ends the connection. It is on the list and on the scale screen.

A scale stays connected when you leave its screen. It disconnects only when you press **Disconnect** or when the link drops.

The app has two screens:

- **Scan**: the scan button and the list of scales with their connection state.
- **Scale**: shows the weight, the timer, the battery level, and the status, and has buttons for tare, for the timer, and for reading the status. The app connects with the weight every 0.1 seconds, the timer every 0.2 seconds, and the battery level every 20 seconds. **Weight every** and **Timer every** change the first two. Below them, a raw data log lists every packet the app writes to the scale (TX) and every packet the scale sends (RX), as hexadecimal bytes.

### Raw data log

The log is the quickest way to see the [Acaia Open Protocol](../../protocol/) at work. It starts with the connection sequence: the identify command and the notification request, after a heartbeat when the name of the scale begins with `PROCHBT`. Press **Tare** or a timer button and the command frame appears as a TX line, followed by RX lines that show the result.

**Pause** freezes the log so that it can be read, and **Clear** empties it. The log keeps the newest 300 lines.

The data comes from `AcaiaScale.rawPackets`. The stream is for reading only: the SDK has no way to send bytes of your own.

## Run it

1. Open `AcaiaExample.xcodeproj` in Xcode 16 or later.
2. Select the `AcaiaExample` scheme and a destination: an iPhone, an iPad, a simulator, or **My Mac**.
3. Run.

The app needs iOS 17 or macOS 14 or later. The SDK itself supports iOS 15 and macOS 12 and later.

### Without a scale

Select **Simulated** on the scan screen and press **Scan**. The SDK contains a simulated Onyx that needs no hardware. Its load rises and holds in a 20-second cycle, and it answers the tare, timer, and status request commands and follows the weight interval. Like Onyx, it sends the timer with every weight.

The iOS Simulator has no Bluetooth, so the app selects **Simulated** there at launch.

### With a scale

Run the app on an iPhone, an iPad, or a Mac, and select a development team for the target under *Signing & Capabilities*. Select **Bluetooth** on the scan screen, and allow Bluetooth when the system asks.

On macOS the app runs in the App Sandbox with the Bluetooth entitlement (`com.apple.security.device.bluetooth`). An app of your own that uses the SDK on macOS needs the same entitlement, and the `NSBluetoothAlwaysUsageDescription` key in its Info.plist. To change the permission later, use *System Settings > Privacy & Security > Bluetooth*.

## Where to look

| File | Content |
| --- | --- |
| `AcaiaExample/ScanViewModel.swift` | `AcaiaCentral`: scanning, connecting, keeping the connections, and following their state. |
| `AcaiaExample/ScaleViewModel.swift` | `AcaiaScale`: reading the update streams, sending commands, and logging the raw packets. |
| `AcaiaExample/ScanView.swift`, `ScaleView.swift` | The SwiftUI screens. |
| `AcaiaExampleUITests/ExampleFlowTests.swift` | UI tests that walk through the steps with the simulated scale. |

## Tests

The UI tests press the buttons of the app in the iOS Simulator, using the simulated scale. They run on iOS only. Run them in Xcode with **Product > Test**, or from the command line:

```sh
xcodebuild test -project AcaiaExample.xcodeproj -scheme AcaiaExample \
  -destination 'platform=iOS Simulator,name=<a simulator on your Mac>'
```

## Launch arguments

For demonstrations and screenshots, the app can do the steps by itself:

| Argument | Effect |
| --- | --- |
| `--auto-connect` | Starts a scan and connects to the first scale found. |
| `--auto-open` | With `--auto-connect`, also opens the scale screen. |
| `--simulated` | Starts with the simulated scale, also on a device or a Mac. |

```sh
xcrun simctl launch booted co.acaia.sdk.example --auto-connect --auto-open
```

On a Mac, pass the arguments to the built app:

```sh
open AcaiaExample.app --args --simulated --auto-connect --auto-open
```

## The Xcode project

`AcaiaExample.xcodeproj` is generated from `project.yml` with [XcodeGen](https://github.com/yonaskolb/XcodeGen). To change the project, edit `project.yml`, then run:

```sh
xcodegen generate
```

Commit both files.
