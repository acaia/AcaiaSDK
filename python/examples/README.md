# Acaia Example for the command line

A small command-line application that uses the Acaia SDK for Python. It runs on Linux, macOS, and Windows. Each step of working with a scale is one SDK call, so that you can see what each call does:

1. **Scan**: `AcaiaCentral.scan()` runs until the first scale is found, then the scan ends.
2. **Connect**: `AcaiaCentral.connect()` connects with the weight every 0.1 seconds and the timer every 0.2 seconds.
3. **Read**: the update streams of `AcaiaScale` keep one line up to date with the weight, the timer, and the battery level. A status is printed when it changes or when you ask for it.
4. **Command**: each key you type, followed by Enter, sends one command.
5. **Disconnect**: `q`, Ctrl+C, the end of the time given with `--duration`, or the end of input ends the connection cleanly. With `--duration`, the end of input only stops the commands, and the readings continue until the time is up.

| Key | Command |
| --- | --- |
| `t` | Tare |
| `s` | Start the timer |
| `p` | Stop the timer |
| `r` | Reset the timer |
| `i` | Request the status |
| `h` | Show the commands |
| `q` | Disconnect and quit |

On Onyx and Pyxis2, the timer starts only from the ready state: to start a stopped timer again, press `r` and then `s`. On Umbra and Umbra Duo, which have no timer, the timer keys do nothing.

### Raw data log

`--raw` prints every packet the application writes to the scale (TX) and every packet the scale sends (RX), as hexadecimal bytes. It is the quickest way to see the [Acaia Open Protocol](../../protocol/) at work. The log starts with the connection sequence: the identify command and the notification request, after a heartbeat when the name of the scale begins with `PROCHBT`. Press `t` or a timer key and the command frame appears as a TX line, followed by RX lines that show the result.

The data comes from `AcaiaScale.raw_packets()`. The stream is for reading only: the SDK has no way to send bytes of your own.

## Run it

From the `python` directory, with [uv](https://docs.astral.sh/uv/):

```sh
cd python
uv run python examples/acaia_cli.py --simulated
```

uv creates the environment and installs the SDK from source the first time. Without uv, install the SDK into a virtual environment and run the script with that environment's Python:

```sh
cd python
python -m venv .venv
.venv/bin/pip install .
.venv/bin/python examples/acaia_cli.py --simulated
```

On Windows, the environment's Python is `.venv\Scripts\python.exe`.

### Without a scale

`--simulated` uses the simulated Onyx of the SDK, which needs no hardware. Its load rises and holds in a 20-second cycle, and it answers the tare, timer, and status request commands and follows the weight interval. Like Onyx, it sends the timer with every weight.

### With a scale

Switch the scale on, keep it near the computer, and run the application without `--simulated`:

```sh
uv run python examples/acaia_cli.py
```

The application connects to the first scale it finds. Bluetooth has its own requirements on each operating system, such as BlueZ on Linux and the Bluetooth permission of the terminal application on macOS. [`../README.md`](../README.md#requirements) lists them.

## Options

| Option | Effect |
| --- | --- |
| `--simulated` | Uses the simulated scale instead of Bluetooth. |
| `--scan-timeout SECONDS` | How long to scan before giving up. 15 seconds by default. |
| `--weight-interval SECONDS` | The time between two weight readings. 0.1 seconds by default. |
| `--timer-interval SECONDS` | The time between two timer readings. 0.2 seconds by default. |
| `--duration SECONDS` | Disconnects after this many seconds, for demonstrations and scripts. `q` still quits earlier, and the end of input no longer ends the session. |
| `--raw` | Prints every raw packet. |
| `-v`, `--verbose` | Prints the log of the SDK. |

The commands can also come from a pipe, for example to tare and start the timer of the simulated scale, show the readings, and disconnect after 5 seconds:

```sh
printf 't\ns\n' | uv run python examples/acaia_cli.py --simulated --duration 5
```

## Where to look

| Function | Content |
| --- | --- |
| `find_scale` | `AcaiaCentral.scan()`: scanning, and ending the scan before connecting. |
| `main` | `AcaiaCentral.connect()`, `async with` for a clean disconnection, and the errors. |
| `start_following` | `AcaiaScale`: reading the update streams and the raw packets. |
| `run_commands` | `AcaiaScale`: sending the commands. |
