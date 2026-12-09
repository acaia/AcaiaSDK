# Acaia Example for Windows

A small WPF app that uses the Acaia SDK. Each step of working with a scale has its own control, so that you can see what each SDK call does:

1. **Scan** starts a scan, and **Stop** ends it. The scales found stay in the list.
2. **Connect** connects to a scale. The list shows the state of each scale: disconnected, connecting, or connected.
3. **Open** shows the screen of a connected scale. **Back** returns to the list.
4. **Disconnect** ends the connection.

A scale stays connected when you leave its screen. It disconnects only when you press **Disconnect**, when the link drops, or when you close the window.

The window has two screens:

- **Scan**: the choice between **Bluetooth** and **Simulated**, the scan buttons, and the list of scales with their connection state and signal strength.
- **Scale**: shows the weight, the timer, the battery level, and the status, and has buttons for tare, for the timer, and for reading the status. The timer buttons are disabled on a scale without a timer. The app connects with the weight every 0.1 seconds, the timer every 0.2 seconds, and the battery level every 20 seconds. **Weight every** and **Timer every** change the first two. Below them, a raw data log lists every packet the app writes to the scale (TX) and every packet the scale sends (RX), as hexadecimal bytes.

### Raw data log

The log is the quickest way to see the [Acaia Open Protocol](../../../protocol/) at work. It starts with the connection sequence: the identify command and the notification request, after a heartbeat when the name of the scale begins with `PROCHBT`. Press **Tare** or a timer button and the command frame appears as a TX line, followed by RX lines that show the result.

**Pause** freezes the log so that it can be read, and **Clear** empties it. The log keeps the newest 300 lines.

The data comes from `AcaiaScale.RawPackets()`. The sequence is for reading only: the SDK has no way to send bytes of your own.

## Run it

Open `dotnet/Acaia.Sdk.slnx` in Visual Studio or Rider, set `Acaia.Example.Wpf` as the startup project, and run. Or, from the command line:

```sh
cd dotnet
dotnet run --project examples/Acaia.Example.Wpf
```

The app runs on Windows 10 version 2004 (build 19041) or later. It builds on any operating system that has the .NET 10 SDK.

### Without a scale

Select **Simulated** on the scan screen and press **Scan**. The SDK contains a simulated Onyx that needs no hardware. Its load rises and holds in a repeating cycle, and it answers the tare, timer, and status request commands and follows the weight interval. Like Onyx, it sends the timer with every weight.

### With a scale

Run the app on a PC with a Bluetooth Low Energy adapter. Select **Bluetooth** on the scan screen and press **Scan**. When Bluetooth is switched off or not available, the scan screen shows why.

## Where to look

| File | Content |
| --- | --- |
| `ViewModels/ScanViewModel.cs` | `AcaiaCentral`: scanning, connecting, keeping the connections, and following their state. |
| `ViewModels/ScaleViewModel.cs` | `AcaiaScale`: reading the update sequences, sending commands, and logging the raw packets. |
| `ViewModels/MainViewModel.cs`, `MainWindow.xaml.cs` | Switching between the screens, and disconnecting every scale when the window closes. |
| `Views/ScanView.xaml`, `Views/ScaleView.xaml` | The WPF screens. |
