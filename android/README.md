# Android

The Kotlin SDK for Android, and an example application that uses it.

| Path | Content |
| --- | --- |
| [`acaia-sdk/`](acaia-sdk/) | The SDK, an Android library with the package `co.acaia.sdk`. |
| [`example/`](example/) | An example application built with Jetpack Compose. |

## Requirements

- Android 8.0 (API level 26) or later. A device with Bluetooth Low Energy, or the Android emulator with the simulated scale.
- Kotlin 2.3 or later. The SDK's API uses suspend functions and `Flow` of kotlinx.coroutines.
- To build the SDK from source: JDK 17 or later, and the Android SDK with API level 36.

## Adding the SDK

The SDK is on Maven Central as `co.acaia:acaia-sdk`. Make sure that the repositories of your build include `mavenCentral()`, and add the dependency to your application module:

```kotlin
dependencies {
    implementation("co.acaia:acaia-sdk:1.0.0")
}
```

kotlinx.coroutines comes with the SDK. You do not have to add it yourself.

### From source

To build the SDK together with your application, copy or check out this repository next to your project, and include the module in your `settings.gradle.kts`:

```kotlin
include(":acaia-sdk")
project(":acaia-sdk").projectDir = file("path/to/AcaiaSDK/android/acaia-sdk")
```

Then depend on the module in place of the package:

```kotlin
dependencies {
    implementation(project(":acaia-sdk"))
}
```

The example application in this repository takes the SDK from the module in the same way.

## Permissions

The SDK's manifest declares the Bluetooth permissions, and they merge into the application's manifest:

- From Android 12 (API level 31): `BLUETOOTH_SCAN`, declared with `neverForLocation`, and `BLUETOOTH_CONNECT`.
- Before Android 12: `BLUETOOTH`, `BLUETOOTH_ADMIN`, and `ACCESS_FINE_LOCATION`. On these versions, scans also find nothing while the location setting of the device is off.

The runtime permissions must be granted before scanning. `AcaiaCentral.requiredPermissions` lists them for the Android version the application runs on:

```kotlin
val launcher = registerForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) { granted ->
    // Start scanning.
}
launcher.launch(AcaiaCentral.requiredPermissions.toTypedArray())
```

When a permission is missing, `scan()` and `connect()` fail with `AcaiaException.BluetoothUnavailable` and the issue `UNAUTHORIZED`. When Bluetooth is switched off, the issue is `POWERED_OFF`, and on a device without Bluetooth Low Energy it is `UNSUPPORTED`. Before Android 12, a scan finds nothing while location services are off, so `scan()` then fails with the issue `LOCATION_OFF`.

Android lets an application start at most five scans in 30 seconds, and a scan started beyond that finds nothing. The SDK delays such a start until the limit allows it.

## Quick start

```kotlin
val central = AcaiaCentral(context)

// Each collection of scan() runs its own scan, until the collector stops.
val found = central.scan().first()

// Connect, and ask for the weight every 0.1 s, the timer every 0.2 s, and the battery every 20 s.
val scale = central.connect(found, EventIntervals(weight = 0.1, timer = 0.2, battery = 20.0))

scope.launch { scale.weightUpdates.collect { weight -> show(weight.value, weight.unit) } }
scope.launch { scale.timerUpdates.collect { timer -> show(timer.elapsed, timer.state) } }
scope.launch { scale.batteryUpdates.collect { percent -> show(percent) } }
scope.launch {
    scale.connectionStates.collect { state ->
        if (state == ConnectionState.Disconnected(DisconnectReason.CONNECTION_LOST)) {
            // The scale went out of range or was switched off.
        }
    }
}

scale.tare()
scale.startTimer()
scale.stopTimer()
scale.resetTimer()
scale.requestStatus() // The answer arrives through statusUpdates.

scale.disconnect()
```

Stop the scan before connecting, as `first()` does here: Android connects less reliably while it scans. A first connection attempt often fails on Android, so the SDK makes a second one before `connect()` fails. Both attempts together take at most 10 seconds.

Keep one `AcaiaCentral` for as long as the application uses scales. Each flow of a scale starts with the latest value and completes when the connection ends. The commands throw `AcaiaException.NotConnected` after the connection has ended. Call `disconnect()` when the scale is no longer needed: the SDK does not close a connection when the `AcaiaScale` object is no longer referenced.

## MTU exchange

Android does not exchange the ATT MTU on its own, and a scale can stay silent until the MTU has been exchanged: it accepts the connection and the commands, and sends no message. The SDK requests an MTU of 247 after it finds the service and waits for the result before it enables notifications, so an application that uses the SDK needs no code for this.

Code that talks to a scale through `BluetoothGatt` directly must do the same: call `requestMtu()` and wait for `onMtuChanged()` before enabling notifications. Section 2.3 of the [protocol specification](../protocol/acaia-open-protocol.md) describes the requirement.

## Simulated scale

`AcaiaCentral.simulated()` returns a central that offers one simulated Onyx named `ACAIAM-O SIMULATED`. It needs no hardware and no permission, so it works in the Android emulator, in previews, and in tests. The simulated scale carries a load that rises and holds in a repeating cycle, and it answers the tare, timer, and status request commands.

## Example application

The example application has two screens. The scan screen chooses between Bluetooth and the simulated scale, scans, and connects. The scale screen shows the weight, the timer, the battery level, and the status, sends the commands, changes the intervals, and logs the raw packets. In the emulator, the application starts with the simulated scale. [`example/README.md`](example/README.md) describes how to run it.

## Tests

The unit tests run on the JVM and need no device. They include the shared test vectors in [`../protocol/vectors`](../protocol/vectors/).

```sh
cd android
./gradlew test assembleDebug
```

The instrumented test of the example application is described in [`example/README.md`](example/README.md#tests).
