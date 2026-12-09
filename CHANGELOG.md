# Changelog

This file lists what each release of the Acaia SDK changed. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the versions follow [Semantic Versioning](https://semver.org/).

The SDKs share one version number, which is also the tag of the release in this repository.

## [1.0.0] - 2026-12-09

The first release.

### Added

- The Acaia Open Protocol: the [specification](protocol/acaia-open-protocol.md) and the test vectors that every SDK is tested against.
- Five SDKs that cover the same four functions: weight, tare, timer, and battery.

  | SDK | Platforms | Requirements | How to add it |
  | --- | --- | --- | --- |
  | Swift | iOS and macOS | iOS 15 or macOS 12, and Swift 6 | Swift Package Manager, with the address of this repository |
  | Kotlin | Android | Android 8.0 (API level 26), and Kotlin 2.3 | Maven Central: `co.acaia:acaia-sdk` |
  | C# | Windows and Linux | .NET 10, and Windows 10 version 2004 or BlueZ 5.55 | NuGet: `Acaia.Sdk` |
  | Python | Linux, macOS, and Windows | Python 3.10 | From source, in `python/` |
  | C | Embedded devices and Linux | A C99 compiler | From source, in `c/` |

- In every SDK:
  - Weight: the real-time weight, its unit, and whether it is stable.
  - Tare.
  - Timer: the timer reading, and the commands start, stop, and reset.
  - Battery: the battery level.
  - Status: the battery level and, on the models that report it, the unit. The scale sends its status by itself, and the SDK can ask for it.
  - The intervals at which the scale reports the weight, the timer, and the battery level.
- In the Swift, Kotlin, C#, and Python SDKs:
  - Scanning for scales and connecting to one, with the Bluetooth framework of the platform.
  - A simulated scale, to develop without a scale.
  - The raw packets of a connection, for diagnostics.
- In the C SDK: a portable core that allocates nothing and does no input or output, and a transport for Linux through BlueZ.
- An example application for each SDK.

[1.0.0]: https://github.com/acaia/AcaiaSDK/releases/tag/1.0.0
