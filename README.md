# Acaia SDK

An open-source SDK for connecting to Acaia scales over Bluetooth Low Energy.

## What it does

The SDK covers four functions, available on every supported scale:

- **Weight**: read real-time weight data.
- **Tare**: reset the scale to zero.
- **Timer**: read the timer and control start, stop, and reset.
- **Battery**: read the battery level.

All other scale functions are outside the scope of this SDK.

## Platforms

The SDK is implemented natively for each platform, using that platform's standard Bluetooth Low Energy framework.

| Platform | Language | Bluetooth framework | Distribution |
| --- | --- | --- | --- |
| iOS and macOS | Swift | Core Bluetooth | Swift Package Manager |
| Android | Kotlin | Android Bluetooth LE API | Maven Central |
| Windows | C# (.NET) | Windows.Devices.Bluetooth (WinRT) | NuGet |
| Linux | C# (.NET) | BlueZ, over D-Bus | NuGet |
| Linux, macOS, and Windows | Python | BlueZ, Core Bluetooth, and WinRT, through bleak | PyPI |
| Embedded devices and Linux | C (C99) | Any stack; BlueZ on Linux | Source, CMake |

The Kotlin SDK is on Maven Central, and the C# SDK is on NuGet. The package on PyPI is not published yet. Until it is, add the Python SDK from source, as its section below describes.

The SDK supports Pearl, Lunar, Onyx, and Pyxis Black. Section 7 of the [protocol specification](protocol/acaia-open-protocol.md) lists the Bluetooth names that identify the models.

### Swift

Requirements: iOS 15 or macOS 12, and Swift 6.

Add the package `https://github.com/acaia/AcaiaSDK` to your project with Swift Package Manager, and add the `AcaiaSDK` library to your target, as described in [`apple/README.md`](apple/README.md). On iOS, add `NSBluetoothAlwaysUsageDescription` to your application's `Info.plist`.

```swift
import AcaiaSDK

let central = AcaiaCentral()

// Find a scale and connect to it.
var found: DiscoveredScale?
for try await discovered in central.scan() {
    found = discovered
    break
}
guard let found else { return }
let scale = try await central.connect(to: found)

// Send commands.
try await scale.tare()
try await scale.startTimer()

// Read the weight. The timer, the battery level, and the status have streams of their own.
for await weight in scale.weightUpdates {
    print(weight.value, weight.unit, weight.isStable)
}
```

To try the SDK without a scale, replace `AcaiaCentral()` with `AcaiaCentral.simulated()`. It offers a simulated Onyx that needs no hardware and also runs in the iOS Simulator.

`central.connect(to: found, intervals: EventIntervals(weight: 0.1, timer: 0.2, battery: 20))` sets how often the scale reports the weight, the timer, and the battery level, in seconds. `scale.setEventIntervals(_:)` changes the intervals during a connection. Without them, a connection uses 0.1, 0.5, and 20 seconds.

`scale.statusUpdates` delivers the status of the scale: the battery level and, on the models that report it, the unit. The scale sends its status by itself, and `scale.requestStatus()` asks for it at once.

For diagnostics, `scale.rawPackets` delivers the bytes of every write and every notification.

A complete application for iOS and macOS is in [`apple/example`](apple/example/). It shows the readings, the commands, and a log of the raw data.

### Kotlin

Requirements: Android 8.0 (API level 26) or later, and Kotlin 2.3 or later.

Add `co.acaia:acaia-sdk:1.0.0` from Maven Central to your Gradle build, as described in [`android/README.md`](android/README.md). The SDK declares the Bluetooth permissions in its manifest. Request `AcaiaCentral.requiredPermissions` at run time before scanning.

```kotlin
import co.acaia.sdk.AcaiaCentral
import kotlinx.coroutines.flow.first

val central = AcaiaCentral(context)

// Find a scale and connect to it.
val found = central.scan().first()
val scale = central.connect(found)

// Send commands.
scale.tare()
scale.startTimer()

// Read the weight. The timer, the battery level, and the status have flows of their own.
scale.weightUpdates.collect { weight ->
    println("${weight.value} ${weight.unit} ${weight.isStable}")
}
```

To try the SDK without a scale, replace `AcaiaCentral(context)` with `AcaiaCentral.simulated()`. It offers the same simulated Onyx as the Swift SDK and also runs in the Android emulator.

The intervals, the status, and the raw packets work as in the Swift SDK: `central.connect(found, EventIntervals(weight = 0.1, timer = 0.2, battery = 20.0))`, `scale.setEventIntervals(...)`, `scale.statusUpdates`, `scale.requestStatus()`, and `scale.rawPackets`. Call `scale.disconnect()` when the application no longer needs the scale.

A complete application is in [`android/example`](android/example/).

### C#

Requirements: .NET 10, and for Bluetooth, a Bluetooth Low Energy adapter with Windows 10 version 2004 (build 19041) or later, or with Linux and BlueZ 5.55 or later.

Add the package `Acaia.Sdk` from NuGet to your project, as described in [`dotnet/README.md`](dotnet/README.md). On Windows, target `net10.0-windows10.0.19041.0`: a desktop application needs no Bluetooth declaration, and a packaged application declares the `bluetooth` device capability. On Linux, target `net10.0`: the application needs access to BlueZ on the system D-Bus.

```csharp
using Acaia.Sdk;

var central = new AcaiaCentral();

// Find a scale and connect to it.
DiscoveredScale? found = null;
await foreach (var discovered in central.ScanAsync())
{
    found = discovered;
    break;
}
await using var scale = await central.ConnectAsync(found!);

// Send commands.
await scale.TareAsync();
await scale.StartTimerAsync();

// Read the weight. The timer, the battery level, and the status have sequences of their own.
await foreach (var weight in scale.WeightUpdates())
{
    Console.WriteLine($"{weight.Value} {weight.Unit} {weight.IsStable}");
}
```

To try the SDK without a scale, replace `new AcaiaCentral()` with `AcaiaCentral.Simulated()`. It offers the same simulated Onyx as the Swift SDK and runs on any operating system.

The intervals, the status, and the raw packets work as in the Swift SDK: `central.ConnectAsync(found, new EventIntervals(TimeSpan.FromSeconds(0.1), TimeSpan.FromSeconds(0.2), TimeSpan.FromSeconds(20)))`, `scale.SetEventIntervalsAsync(...)`, `scale.StatusUpdates()`, `scale.RequestStatusAsync()`, and `scale.RawPackets()`. Call `scale.DisconnectAsync()`, or dispose the scale, when the application no longer needs it.

A complete application for Windows is in [`dotnet/examples/Acaia.Example.Wpf`](dotnet/examples/Acaia.Example.Wpf/), and a console application for Linux, Windows, and macOS is in [`dotnet/examples/Acaia.Example.Console`](dotnet/examples/Acaia.Example.Console/).

### Python

Requirements: Python 3.10 or later, and for Bluetooth, BlueZ on Linux, macOS 10.15 or later, or Windows 10 version 1709 or later.

Install the `python` directory into your environment, for example with `pip install path/to/AcaiaSDK/python`, as described in [`python/README.md`](python/README.md).

```python
import asyncio
from contextlib import aclosing

from acaia_sdk import AcaiaCentral


async def main() -> None:
    central = AcaiaCentral()

    # Find a scale, end the scan, and connect.
    async with aclosing(central.scan()) as scan:
        found = await anext(scan)
    async with await central.connect(found) as scale:
        # Send commands.
        await scale.tare()
        await scale.start_timer()

        # Read the weight. The timer, the battery level, and the status have iterators of their own.
        async for weight in scale.weight_updates():
            print(weight.value, weight.unit.value, weight.is_stable)


asyncio.run(main())
```

To try the SDK without a scale, replace `AcaiaCentral()` with `AcaiaCentral.simulated()`. It offers the same simulated Onyx as the Swift SDK and runs on any operating system.

The intervals, the status, and the raw packets work as in the Swift SDK: `central.connect(found, EventIntervals(weight=0.1, timer=0.2, battery=20))`, `scale.set_event_intervals(...)`, `scale.status_updates()`, `scale.request_status()`, and `scale.raw_packets()`. Call `scale.disconnect()`, or leave `async with`, when the application no longer needs the scale.

A command-line application is in [`python/examples`](python/examples/).

### C

Requirements: a C99 compiler. For the Linux transport: BlueZ and `libsystemd`.

The C SDK is for espresso machines, grinders, and other devices with a Bluetooth stack of their own. Its core library does no Bluetooth, allocation, or I/O: your code passes it the notifications of the scale and the time, and it hands back the commands to write and the readings. Add `c/src/*.c` and `c/include` to your firmware, or build with CMake, as described in [`c/README.md`](c/README.md). On Linux, the optional `acaia_linux` library connects through BlueZ.

```c
#include "acaia/acaia.h"

acaia_session session;
acaia_session_init(&session, acaia_model_from_name(name, name_length), needs_heartbeat, NULL);
acaia_session_start(&session, now_ms, &sink);

// For each notification, and when the session's next deadline comes:
acaia_session_receive(&session, bytes, length, now_ms, &sink);
acaia_session_advance(&session, now_ms, &sink);

// Commands, once the sink has received ACAIA_EVENT_READY:
acaia_session_tare(&session, now_ms, &sink);
acaia_session_timer(&session, ACAIA_TIMER_START, now_ms, &sink);
```

The sink is a callback that writes each command to the scale and receives the weight, timer, battery, and status readings.

A command-line program for Linux is in [`c/examples/linux-cli`](c/examples/linux-cli/), and the skeleton of a firmware port is in [`c/examples/porting`](c/examples/porting/).

## Open Protocol

Developers who prefer to implement their own connection can use the [Acaia Open Protocol specification](protocol/) instead of the SDK. It covers the same four functions on the same scales, and comes with test vectors for checking an implementation.

## Repository layout

| Path | Content |
| --- | --- |
| [`protocol/`](protocol/) | The Acaia Open Protocol specification and its test vectors. |
| [`apple/`](apple/) | The Swift SDK for iOS and macOS, with an example application for iOS and macOS. |
| `Package.swift` | The Swift package manifest. It stays at the root so that Swift Package Manager can add the SDK by the repository's URL. |
| [`android/`](android/) | The Kotlin SDK for Android, with an example Android application. |
| [`dotnet/`](dotnet/) | The C# SDK for Windows and Linux, with an example WPF application and an example console application. |
| [`python/`](python/) | The Python SDK for Linux, macOS, and Windows, with an example command-line application. |
| [`c/`](c/) | The C SDK for embedded devices and Linux, with a Linux command-line example and a porting skeleton. |
| `scripts/` | Maintenance scripts used by continuous integration. |

## Stability

The protocol is versioned. Firmware updates will not break the four functions listed above.

[`CHANGELOG.md`](CHANGELOG.md) lists what each release changed.

## License

The SDK and its sample applications are licensed under the [Apache License, Version 2.0](LICENSE). They are free to use, including in commercial applications.

The license does not grant any right to use Acaia's trademarks.

### Attribution

Applications that include the Acaia SDK must reproduce the contents of the [NOTICE](NOTICE) file, typically on their About or third-party licenses screen:

> Acaia SDK — Copyright 2026 Acaia Corp. Licensed under the Apache License, Version 2.0.

## Works with Acaia badge

The Works with Acaia badge tells users that an application is compatible with Acaia scales. Displaying it is optional. Use of the badge is governed by the Acaia Badge Guidelines, which must be accepted before the badge is displayed.

## Support and contributing

Support for the SDK is provided through GitHub Issues. Contributions are welcome through pull requests.
