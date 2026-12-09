# Acaia Example for Linux

A command-line program that uses the C SDK and its Linux transport. It goes through each step of working with a scale:

1. **Scan.** It scans for 5 seconds (`--scan-seconds N` to change it), then prints the list of the scales heard, once, strongest signal first, with their address, name, model, and signal strength. Each scale appears once.
2. **Choose and connect.** Type the number of a scale and Enter. With an argument, it connects to the strongest scale that matches without asking: an address such as `AA:BB:CC:DD:EE:FF`, or the start of a name such as `PEARLS`. With `--watch`, it scans continuously and prints a new list after each window until you choose; each list replaces the one before, so a scale that has gone drops out. Choosing a scale stops the scan.
3. **Read.** It prints the weight, the timer, the battery level, and the status as the scale reports them. The weight arrives every 0.1 seconds, the timer every 0.5 seconds, and the battery level every 20 seconds.
4. **Send commands** from the keyboard:

   | Key | Command |
   | --- | --- |
   | `t` | Tare. |
   | `s` | Start the timer. |
   | `x` | Stop the timer. |
   | `r` | Reset the timer. |
   | `i` | Request the status. |
   | `q` | Quit. |

5. **Disconnect.** `q`, Ctrl-C, or the end of standard input disconnects cleanly. The program also ends when the link drops, or when the scale has sent nothing for 5 seconds.

```text
$ ./acaia-cli
Acaia C SDK 1.0.0
scanning for 5 s ...
2 scales found
 1  AA:BB:CC:DD:EE:FF  PEARLS-1A2B           Pearl S       -60 dBm
 2  11:22:33:44:55:66  LUNAR-1234            Lunar         -72 dBm
choose a scale: its number and Enter
1
connecting to PEARLS-1A2B (AA:BB:CC:DD:EE:FF) ...
connected. Keys: t tare, s start, x stop, r reset, i status, q quit
weight  0.0 g
weight  12.6 g  (changing)
timer   0:01.4
battery 90 %
status  battery 90 %, unit g
disconnected
```

## Run it

You need Linux with BlueZ 5.55 or later running, a Bluetooth Low Energy adapter, and the packages listed in [the requirements](../../README.md#requirements).

```sh
cd c
cmake -S . -B build -DACAIA_BUILD_EXAMPLES=ON
cmake --build build
./build/examples/linux-cli/acaia-cli                     # scan 5 s, then choose
./build/examples/linux-cli/acaia-cli LUNAR               # the strongest scale whose name starts with LUNAR
./build/examples/linux-cli/acaia-cli --scan-seconds 10   # a longer scan
./build/examples/linux-cli/acaia-cli --watch             # a new list every 5 s until you choose
```

Wake the scale before you scan. A scale that is connected to another device, such as a phone, does not advertise: disconnect it there first.

If the program reports that Bluetooth is not available, check that the service runs (`systemctl status bluetooth`) and that the adapter is on (`bluetoothctl power on`). If it reports that it is not allowed to use Bluetooth, run it as a user that the D-Bus policy of BlueZ admits, which on most distributions is the user logged in at the console.

## Where to look

| Part of `main.c` | Content |
| --- | --- |
| `scan_for_scale`, `on_scan_result`, `show_list` | Scanning with the transport, single or continuous, and choosing a scale. |
| `connect_and_run` | Connecting, starting the session, and disconnecting. |
| `on_effect` | The effect callback: writing the commands, and reporting timer writes with `acaia_session_timer_written`. |
| `run_session`, `poll_timeout` | The event loop: one `poll` on the Bluetooth file descriptor and standard input, with a timeout that is the earlier of the transport's and the session's. |
| `handle_key` | The commands. |
