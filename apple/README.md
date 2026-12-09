# Apple

The Swift SDK for iOS and macOS, and an example application that uses it.

| Path | Content |
| --- | --- |
| [`Sources/AcaiaSDK/`](Sources/AcaiaSDK/) | The SDK, a Swift library with the module `AcaiaSDK`. |
| [`Tests/AcaiaSDKTests/`](Tests/AcaiaSDKTests/) | The unit tests, with Swift Testing. |
| [`example/`](example/) | An example application built with SwiftUI, for iPhone, iPad, and Mac. |

The package manifest, [`Package.swift`](../Package.swift), is at the root of the repository, so that Swift Package Manager can add the SDK by the repository's URL.

## Requirements

- iOS 15 or macOS 12 or later. A device with Bluetooth Low Energy, or the iOS Simulator with the simulated scale.
- Swift 6. The SDK's API uses `async` functions and `AsyncStream`.
- To build: Xcode 16 or later.

## Adding the SDK

In Xcode, choose *File > Add Package Dependencies*, enter `https://github.com/acaia/AcaiaSDK`, and add the `AcaiaSDK` library to your target.

In a `Package.swift` of your own, add the package to the dependencies, and the product to your target:

```swift
dependencies: [
    .package(url: "https://github.com/acaia/AcaiaSDK", from: "1.0.0"),
],
targets: [
    .target(name: "YourTarget", dependencies: [.product(name: "AcaiaSDK", package: "AcaiaSDK")]),
]
```

Swift Package Manager reads the versions from the tags of the repository. There is no package to download from a registry.

## Bluetooth permission

On iOS, add `NSBluetoothAlwaysUsageDescription` to the application's `Info.plist`. The system asks the user for permission at the first scan.

On macOS, a sandboxed application needs the Bluetooth entitlement, `com.apple.security.device.bluetooth`, and the same `Info.plist` key.

When Bluetooth cannot be used, `scan()` and `connect(to:)` fail with `AcaiaError.bluetoothUnavailable`. Its issue is `.poweredOff`, `.unauthorized`, or `.unsupported`.

## Quick start

```swift
let central = AcaiaCentral()

// The scan runs until the loop stops reading.
var found: DiscoveredScale?
for try await discovered in central.scan() {
    found = discovered
    break
}
guard let found else { return }

// Connect, and ask for the weight every 0.1 s, the timer every 0.2 s, and the battery every 20 s.
let scale = try await central.connect(to: found, intervals: EventIntervals(weight: 0.1, timer: 0.2, battery: 20))

Task { for await weight in scale.weightUpdates { show(weight.value, weight.unit) } }
Task { for await timer in scale.timerUpdates { show(timer.elapsed, timer.state) } }
Task { for await percent in scale.batteryUpdates { show(percent) } }
Task {
    for await state in scale.connectionStates where state == .disconnected(.connectionLost) {
        // The scale went out of range or was switched off.
    }
}

try await scale.tare()
try await scale.startTimer()
try await scale.stopTimer()
try await scale.resetTimer()
try await scale.requestStatus() // The answer arrives through statusUpdates.

await scale.disconnect()
```

Keep one `AcaiaCentral` for as long as the application uses scales. Each stream of a scale ends when the connection ends. The commands throw `AcaiaError.notConnected` after the connection has ended. `scale.hasTimer` is `false` for Umbra and Umbra Duo, which have no timer. A scale whose name begins with `ACAIAS` but not with `ACAIAS-P` is treated as Umbra.

## Errors

The SDK throws `AcaiaError`. Its `localizedDescription` is a sentence for the user.

| Case | When |
| --- | --- |
| `bluetoothUnavailable` | Bluetooth cannot be used. The issue is `.poweredOff`, `.unauthorized`, or `.unsupported`. |
| `scaleNotFound` | The scale is not known. Connect to a scale that the current scan reported. |
| `connectionFailed` | The connection could not be established. |
| `connectionTimedOut` | The link did not open within 10 seconds. |
| `serviceNotFound` | The device does not offer a service of the protocol. |
| `connectionLost` | The link dropped, or the scale stopped sending data. |
| `notConnected` | The scale is no longer connected. |

## Simulated scale

`AcaiaCentral.simulated()` returns a central that offers one simulated Onyx named `ACAIAM-O SIMULATED`. It needs no hardware and no permission, so it works in the iOS Simulator, in previews, and in tests. The simulated scale carries a load that rises and holds in a repeating cycle, and it answers the tare, timer, and status request commands.

## Logging

The SDK writes to the unified system log with the subsystem `co.acaia.sdk`. Read it in Console or with `log stream --predicate 'subsystem == "co.acaia.sdk"'`.

## Example application

The example application has two screens. The scan screen chooses between Bluetooth and the simulated scale, scans, and connects, opens, and disconnects each scale. The scale screen shows the weight, the timer, the battery level, and the status, sends the commands, changes the weight and timer intervals, and logs the raw packets. [`example/README.md`](example/README.md) describes how to run it.

## Tests

The unit tests run on macOS and need no hardware. They include the shared test vectors in [`../protocol/vectors`](../protocol/vectors/). Run them from the root of the repository:

```sh
swift test
```

The UI tests of the example application are described in [`example/README.md`](example/README.md#tests).
