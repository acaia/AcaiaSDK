# Acaia Example for the console

A small console app that uses the Acaia SDK. It runs on Linux, Windows, and macOS, and shows the whole life of a connection in a terminal:

1. It chooses between Bluetooth and the simulated scale, from the command line.
2. It scans for a few seconds and lists the scales found, with their Bluetooth address and signal strength.
3. It connects to the scale you choose. When only one scale was found, it connects to it at once.
4. It shows the weight, the timer, the battery level, and the unit on one line that updates live, and sends commands when you press keys.
5. It disconnects when you press **q** or Ctrl+C, and ends when the connection is lost.

The app connects with the weight every 0.1 seconds, the timer every 0.2 seconds, and the battery level every 20 seconds.

| Key | Command |
| --- | --- |
| **t** | Tare. |
| **s** | Start the timer. |
| **x** | Stop the timer. |
| **r** | Reset the timer. |
| **u** | Request the status. The battery level and, on the models that report it, the unit appear on a line of their own. |
| **q** | Disconnect and quit. Ctrl+C does the same. |

On Onyx and Pyxis2, the timer starts only from the ready state: press **r** before **s** to start a stopped timer again. Umbra and Umbra Duo have no timer, and the timer keys do nothing.

## Run it

```sh
cd dotnet
dotnet run --project examples/Acaia.Example.Console -- [options]
```

| Option | Effect |
| --- | --- |
| `--simulated` | Use the simulated scale of the SDK instead of Bluetooth. |
| `--scan-seconds N` | Scan for N seconds before listing the scales. The default is 5. |
| `--verbose` | Print the log messages of the SDK, which help when Bluetooth does not behave as expected. |
| `--help` | Print the options. |

The app builds with the .NET 10 SDK on any operating system. On Windows it targets `net10.0-windows10.0.19041.0` and uses the Windows Bluetooth API. Elsewhere it targets `net10.0`, which uses BlueZ on Linux.

When the input is not a terminal, for example when it comes from a pipe, the app reads one line at a time and treats each character as a key. When the output is not a terminal, it prints the live line once a second instead of updating it in place.

### Without a scale

```sh
dotnet run --project examples/Acaia.Example.Console -- --simulated
```

The SDK contains a simulated Onyx that needs no hardware. Its load rises and holds in a repeating cycle, and it answers the tare, timer, and status request commands.

### With a scale on Linux

The computer needs BlueZ 5.55 or later and a Bluetooth Low Energy adapter, and the user needs permission to call BlueZ on the system bus. [`../../README.md`](../../README.md#linux) describes the requirements, including how to run the app in a container. Switch the scale on, bring it close, and run the app without options.

When Bluetooth cannot be used, the app prints the error of the SDK and a hint, for example to switch the adapter on with `bluetoothctl power on`, or to add the user to the `bluetooth` group.

### With a scale on Windows

Run the app on Windows 10 version 2004 (build 19041) or later, on a PC with a Bluetooth Low Energy adapter.

## Where to look

| File | Content |
| --- | --- |
| `Program.cs` | Choosing the central, handling Ctrl+C, and reporting errors. |
| `ScalePicker.cs` | `AcaiaCentral.ScanAsync`: scanning for a fixed time and choosing a scale. |
| `LiveSession.cs` | `AcaiaCentral.ConnectAsync` and `AcaiaScale`: reading the update sequences, sending commands, following the connection state, and disconnecting. |
| `LiveDisplay.cs` | The live line. |
| `Options.cs`, `Hints.cs` | The command line options, and the hints shown after an error. |
