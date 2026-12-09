# .NET

The C# SDK for Windows and Linux, and two example applications that use it.

| Path | Content |
| --- | --- |
| [`src/Acaia.Sdk/`](src/Acaia.Sdk/) | The SDK, a .NET library with the namespace `Acaia.Sdk`. |
| [`tests/Acaia.Sdk.Tests/`](tests/Acaia.Sdk.Tests/) | The unit tests, with xUnit. |
| [`examples/Acaia.Example.Wpf/`](examples/Acaia.Example.Wpf/) | An example application for Windows, built with WPF. |
| [`examples/Acaia.Example.Console/`](examples/Acaia.Example.Console/) | An example console application for Linux, Windows, and macOS. |
| `Acaia.Sdk.slnx` | The solution that holds the four projects. |

## Requirements

- The .NET 10 SDK. The SDK, not only the runtime, is needed to build and run the projects. See [Installing the .NET SDK](#installing-the-net-sdk).
- For Bluetooth on Windows: Windows 10 version 2004 (build 19041) or later, and a Bluetooth Low Energy adapter.
- For Bluetooth on Linux: BlueZ 5.55 or later, its service `bluetoothd` running, the system D-Bus, and a Bluetooth Low Energy adapter. See [Linux](#linux).
- For the simulated scale: any operating system that runs .NET 10.

The SDK targets `net10.0` and `net10.0-windows10.0.19041.0`, with the same API in both:

- The Windows target reaches scales with the Windows Runtime API `Windows.Devices.Bluetooth`.
- The `net10.0` target reaches scales on Linux through BlueZ, the Bluetooth service of Linux, on the system D-Bus. It uses the [Tmds.DBus.Protocol](https://github.com/tmds/Tmds.DBus) library, and no native code. On other operating systems, including Windows and macOS, its Bluetooth central fails with `BluetoothUnavailable`, and only the simulated scale works.

### Installing the .NET SDK

Windows does not include the .NET SDK. On Windows 10 or 11, install it with winget:

```powershell
winget install Microsoft.DotNet.SDK.10
```

Or download the SDK installer from [dotnet.microsoft.com](https://dotnet.microsoft.com/download/dotnet/10.0). On Windows, the SDK includes the desktop components that WPF needs.

On macOS and Linux, use the installer or package from the same page.

Open a new terminal after installing, so that `dotnet` is on the path, and check the version:

```powershell
dotnet --list-sdks
```

The list should include a 10.0 version.

## Adding the SDK

The SDK is on NuGet as [`Acaia.Sdk`](https://www.nuget.org/packages/Acaia.Sdk). Add it to your project:

```sh
dotnet add package Acaia.Sdk
```

Or add the reference to the project file yourself:

```xml
<ItemGroup>
  <PackageReference Include="Acaia.Sdk" Version="1.0.0" />
</ItemGroup>
```

To reach scales over Bluetooth on Windows, the application targets Windows 10 version 2004 or later, for example `net10.0-windows10.0.19041.0`. On Linux, it targets `net10.0`. An application for both can choose its target framework by operating system, as the [console example](examples/Acaia.Example.Console/Acaia.Example.Console.csproj) does.

### From source

To build the SDK together with your application, copy or check out this repository next to your project, and reference the project in place of the package:

```xml
<ItemGroup>
  <ProjectReference Include="path/to/AcaiaSDK/dotnet/src/Acaia.Sdk/Acaia.Sdk.csproj" />
</ItemGroup>
```

The example applications in this repository reference the project in the same way.

## Windows

A desktop application that is not packaged, such as a WPF, Windows Forms, or console application, needs no capability declaration: Windows lets it use Bluetooth Low Energy.

A packaged application (MSIX) declares the `bluetooth` device capability in its `Package.appxmanifest`:

```xml
<Capabilities>
  <DeviceCapability Name="bluetooth" />
</Capabilities>
```

## Linux

On Linux, `new AcaiaCentral()` talks to BlueZ over the system D-Bus. The application needs no special privileges, only access to BlueZ.

### BlueZ version

The SDK needs BlueZ 5.55 or later. It writes commands with the `type` option of `WriteValue`, which BlueZ 5.51 introduced, and it is meant for the BlueZ versions of current distributions: 5.55 is the version of Debian 11 and Raspberry Pi OS based on it, and Ubuntu 22.04 and later have newer ones. Check the version with:

```sh
bluetoothctl --version
```

### Adapter

The adapter must be switched on. `bluetoothctl show` lists it, and `bluetoothctl power on` switches it on. When `rfkill list` shows it as blocked, `rfkill unblock bluetooth` unblocks it. The SDK uses the first adapter, usually `hci0`.

### Permissions

The application calls BlueZ on the system bus, which a D-Bus policy controls, usually in `/usr/share/dbus-1/system.d/bluetooth.conf` or `/etc/dbus-1/system.d/bluetooth.conf`. The policy of BlueZ lets every user call it, but some distributions, such as Raspberry Pi OS, let only the members of the `bluetooth` group do so. When the SDK reports `Unauthorized`, add the user to the group and log in again:

```sh
sudo usermod -aG bluetooth "$USER"
```

The application does not need to run as root, and needs no capabilities such as `CAP_NET_ADMIN`.

### Containers

In a container, the application reaches the BlueZ of the host through the socket of the system bus. Mount the directory that holds it:

```sh
docker run -v /run/dbus:/run/dbus ...
```

The container needs no host network and no privileged mode. The D-Bus policy of the host applies to the user of the container, by its user ID. Without the mount, the SDK reports `BluetoothUnavailable` with `Unsupported`. A different socket can be given with the environment variable `DBUS_SYSTEM_BUS_ADDRESS`, for example `unix:path=/run/dbus/system_bus_socket`.

### Scanning

BlueZ remembers the devices it has seen, and does not announce them again. A scan therefore starts by reporting the supported scales BlueZ already knows, and then the scales it finds. A scale that BlueZ remembers may be out of range. Connecting to it then fails with `ConnectionTimedOut`.

After that, a scale is reported again only when its name or its signal strength changes, and BlueZ reports a new signal strength only when it differs by 8 dBm or more from the last one. A scale that sits still near the computer may therefore be reported only once or twice in a whole scan. On Linux, discoveries are not a heartbeat: a scale that is no longer reported has not necessarily gone away, and the signal strength of a discovery may be some time old. To list the scales nearby, collect the discoveries for a few seconds, as the console example does.

### Disconnecting

`DisconnectAsync`, and the end of a connection attempt that failed, always ask BlueZ to disconnect the device, with `Device1.Disconnect`. This also applies to a scale that was already connected before the application connected to it, for example with `bluetoothctl` or by another application: BlueZ then disconnects it for every application on the computer.

BlueZ finishes a disconnection about two seconds after it is asked for. `DisconnectAsync` does not wait for it. Connecting to the same scale again right away, with the same `AcaiaCentral`, waits until the disconnection has finished, within the 10 seconds of the connection.

## Quick start

```csharp
using Acaia.Sdk;

var central = new AcaiaCentral();

// Each enumeration of ScanAsync runs its own scan, until the enumeration stops. Leaving the loop
// ends the scan before connecting: Windows connects less reliably while it scans.
DiscoveredScale? found = null;
await foreach (var discovered in central.ScanAsync(cancellationToken))
{
    found = discovered;
    break;
}

// Connect, and ask for the weight every 0.1 s, the timer every 0.2 s, and the battery every 20 s.
var intervals = new EventIntervals(TimeSpan.FromSeconds(0.1), TimeSpan.FromSeconds(0.2), TimeSpan.FromSeconds(20));
await using var scale = await central.ConnectAsync(found!, intervals, cancellationToken);

_ = Task.Run(async () =>
{
    await foreach (var weight in scale.WeightUpdates(cancellationToken))
    {
        Console.WriteLine($"{weight.Value} {weight.Unit} {weight.IsStable}");
    }
});
_ = Task.Run(async () =>
{
    await foreach (var state in scale.ConnectionStates(cancellationToken))
    {
        if (state == ConnectionState.Disconnected(DisconnectReason.ConnectionLost))
        {
            // The scale went out of range or was switched off.
        }
    }
});

await scale.TareAsync();
await scale.StartTimerAsync();
await scale.StopTimerAsync();
await scale.ResetTimerAsync();
await scale.RequestStatusAsync(); // The answer arrives through StatusUpdates.

await scale.DisconnectAsync();
```

`TimerUpdates`, `BatteryUpdates`, and `StatusUpdates` work like `WeightUpdates`. Each enumeration starts with the latest value and ends when the connection ends. The last `ConnectionStates` value, `Disconnected`, arrives before the sequences end. A subscriber that reads slowly receives the newest 64 values. `SetEventIntervalsAsync` changes the intervals later.

Keep one `AcaiaCentral` for as long as the application uses scales. Call `DisconnectAsync`, or dispose the scale with `await using`, when it is no longer needed: the SDK does not close a connection when the `AcaiaScale` object is no longer referenced.

On Onyx and Pyxis2, the timer starts only from the ready state. To restart a stopped timer, call `ResetTimerAsync` first, and then `StartTimerAsync`. A scale can miss a timer command that directly follows another one, so the SDK writes each timer command at least 250 ms after the previous one. Umbra and Umbra Duo have no timer: `HasTimer` is `false`, and the timer methods do nothing. A scale whose name begins with `ACAIAS` but not with `ACAIAS-P` is treated as Umbra.

To log what the SDK does, pass an `ILoggerFactory` from `Microsoft.Extensions.Logging` to the constructor of `AcaiaCentral` or to `AcaiaCentral.Simulated`. The categories are `Acaia.Sdk.Central`, `Acaia.Sdk.Session`, `Acaia.Sdk.Bluetooth`, and `Acaia.Sdk.Simulator`. For diagnostics, `RawPackets` delivers the bytes of every write and every notification, starting with the 64 most recent ones.

## Errors

The SDK throws `AcaiaException`. Its `Kind` says what went wrong, and its `Message` is a sentence for the user.

| Kind | When |
| --- | --- |
| `BluetoothUnavailable` | Bluetooth cannot be used. `Issue` is `PoweredOff`, `Unauthorized`, or `Unsupported`. |
| `ScaleNotFound` | Windows cannot reach the scale, or BlueZ no longer knows it. Scan again. |
| `ConnectionFailed` | The connection could not be established. |
| `ConnectionTimedOut` | The link did not open within 10 seconds. |
| `ServiceNotFound` | The device does not offer a service of the protocol. |
| `ConnectionLost` | The scale stopped answering before the connection was ready. A later loss arrives through `ConnectionStates`. |
| `NotConnected` | A command was sent before the scale was connected or after the connection ended. |

Cancelling a token throws `OperationCanceledException`, as usual in .NET.

On Linux, the conditions of BlueZ map to these kinds:

| Condition | Kind | Issue |
| --- | --- | --- |
| The system bus cannot be reached, `bluetoothd` is not running, or there is no adapter. | `BluetoothUnavailable` | `Unsupported` |
| The adapter is switched off or blocked, also during a scan. | `BluetoothUnavailable` | `PoweredOff` |
| The D-Bus policy does not let the application call BlueZ. | `BluetoothUnavailable` | `Unauthorized` |
| During a scan: the adapter is removed, `bluetoothd` stops or restarts, or the connection to the system bus ends. | `BluetoothUnavailable` | `Unsupported` |
| During a scan: the adapter stops discovering, although the scan did not ask it to, for example after a reset. | `BluetoothUnavailable` | `Unsupported` |
| BlueZ does not know the device. | `ScaleNotFound` | |
| BlueZ fails to connect, or the device disconnects before its services are known. | `ConnectionFailed` | |
| The device does not connect, or its services are not known, within the time limit. | `ConnectionTimedOut` | |
| BlueZ refuses a write. | `ConnectionLost` | |

A scan that ends with one of these errors can be started again once the cause is gone. A connection that drops, a device that BlueZ removes, a `bluetoothd` that stops, or a connection to the system bus that ends, after the scale is connected, arrives through `ConnectionStates` as `Disconnected(ConnectionLost)`.

## Simulated scale

`AcaiaCentral.Simulated()` returns a central that offers one simulated Onyx named `ACAIAM-O SIMULATED`. It needs no hardware, so it works on any operating system, in design-time previews, and in tests. The simulated scale carries a load that rises and holds in a repeating cycle, and it answers the tare, timer, and status request commands.

## Example applications

Two example applications use the SDK. Each has a README that describes how to run it.

- [`examples/Acaia.Example.Wpf`](examples/Acaia.Example.Wpf/README.md), for Windows, has two screens. The scan screen chooses between Bluetooth and the simulated scale, scans, and connects, opens, and disconnects each scale. The scale screen shows the weight, the timer, the battery level, and the status, sends the commands, changes the weight and timer intervals, and logs the raw packets. A scale stays connected when its screen closes, until it is disconnected.
- [`examples/Acaia.Example.Console`](examples/Acaia.Example.Console/README.md), for Linux, Windows, and macOS, runs in a terminal. It chooses between Bluetooth and the simulated scale from the command line, scans, lets you pick a scale, connects, shows the weight, the timer, the battery level, and the status live, and sends the commands from the keyboard.

```sh
cd dotnet
dotnet run --project examples/Acaia.Example.Console -- --simulated
```

## Tests

The unit tests run on any operating system and need no hardware. They include the shared test vectors in [`../protocol/vectors`](../protocol/vectors/). The tests of the Linux transport run it against a fake of the D-Bus interface of BlueZ.

```sh
cd dotnet
dotnet test
```

The integration tests in [`tests/Acaia.Sdk.Tests/MockBlueZ`](tests/Acaia.Sdk.Tests/MockBlueZ/) run the Linux transport over real D-Bus messages, against the `bluez5` template of [python-dbusmock](https://github.com/martinpitt/python-dbusmock) on a private bus. They need `dbus-daemon` and python-dbusmock, and are reported as skipped where those are missing. On Debian and Ubuntu:

```sh
sudo apt-get install dbus python3-dbusmock
```

CI sets `ACAIA_REQUIRE_MOCK_BLUEZ=1`, which makes them fail instead of skip when the tools are missing.

## Differences from the Swift SDK

The C# SDK follows the same protocol code and behaves like the Swift SDK. Its API follows .NET conventions:

- Methods end in `Async` and take a `CancellationToken`. Cancelling throws `OperationCanceledException`.
- The update sequences are methods that return `IAsyncEnumerable<T>`, such as `WeightUpdates()`. Each enumeration is a subscriber of its own.
- Errors are `AcaiaException` with an `AcaiaErrorKind`, instead of the `AcaiaError` enumeration.
- `DiscoveredScale.Id` is the Bluetooth address of the scale, as a `ulong`. `DiscoveredScale.Create` builds a value for previews, and returns `null` for a name that is not a supported scale.
- `EventIntervals` holds `TimeSpan` values.
- A scale is closed with `DisconnectAsync` or `DisposeAsync`. Releasing the object does not close the connection.
- Logging goes to `Microsoft.Extensions.Logging`.
- A timer command that fails because the scale is not connected does not use up a value of the timer command counter.
