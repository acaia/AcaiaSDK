# Python

The Python SDK for Linux, macOS, and Windows, and an example command-line application that uses it.

| Path | Content |
| --- | --- |
| [`src/acaia_sdk/`](src/acaia_sdk/) | The SDK, a Python package named `acaia_sdk`. |
| [`tests/`](tests/) | The unit tests, with pytest. |
| [`examples/`](examples/) | An example command-line application. |
| `pyproject.toml` | The project: the distribution `acaia-sdk`, its dependency, and the development tools. |
| `LICENSE`, `NOTICE` | Copies of the repository's license files, for the packages. CI checks that they match. |

## Requirements

- Python 3.10 or later. The SDK's API uses `asyncio`: async functions and async iterators.
- [bleak](https://github.com/hbldh/bleak) 3.1 or later, which the SDK installs as its only dependency. Bleak reaches Bluetooth through the standard framework of each operating system.
- For the simulated scale: any operating system that runs Python. No Bluetooth adapter is needed.

For Bluetooth, each operating system has its own requirements:

| Operating system | Requirements |
| --- | --- |
| Linux | BlueZ 5.55 or later, with the `bluetoothd` service running, and a Bluetooth Low Energy adapter. |
| macOS | macOS 10.15 or later. The application that runs Python needs the Bluetooth permission. |
| Windows | Windows 10 version 1709 or later, and a Bluetooth Low Energy adapter. |

### Linux

The SDK talks to BlueZ over D-Bus. Most desktop distributions install and start BlueZ. Otherwise, install the `bluez` package of the distribution and start the service:

```sh
sudo systemctl enable --now bluetooth
```

Check that the adapter is powered on with `bluetoothctl show`, and switch it on with `bluetoothctl power on`. An adapter that is switched off makes `scan()` fail with `BLUETOOTH_UNAVAILABLE` and the issue `POWERED_OFF`.

A user who is not allowed to use BlueZ gets the issue `UNAUTHORIZED`. On most distributions, members of the `bluetooth` group are allowed:

```sh
sudo usermod -aG bluetooth "$USER"
```

Log out and in again for the group to take effect. In a container, BlueZ runs on the host: share the system D-Bus socket, `/run/dbus/system_bus_socket`, with the container. Without it, `scan()` fails with the issue `UNSUPPORTED`.

### macOS

macOS asks for the Bluetooth permission at the first scan. The permission belongs to the application that starts Python, such as Terminal, iTerm, or Visual Studio Code, and not to Python itself. To change it later, use *System Settings > Privacy & Security > Bluetooth*. Without it, `scan()` fails with the issue `UNAUTHORIZED`.

On macOS, `DiscoveredScale.id` is a UUID that macOS assigns to the scale, not its Bluetooth address. It is stable on one Mac and differs between Macs.

### Windows

A desktop application or a script needs no capability declaration. A packaged application (MSIX) declares the `bluetooth` device capability in its manifest.

## Installing from source

No package has been published yet. Copy or check out this repository, and install the SDK from the `python` directory into your environment.

With pip:

```sh
pip install path/to/AcaiaSDK/python
```

With uv, in your project:

```sh
uv add path/to/AcaiaSDK/python
```

The distribution is named `acaia-sdk`, version `1.0.0`, and the package it installs is `acaia_sdk`. The package includes type information (`py.typed`).

## Quick start

```python
import asyncio
from contextlib import aclosing

from acaia_sdk import AcaiaCentral, ConnectionState, DisconnectReason, EventIntervals


async def main() -> None:
    central = AcaiaCentral()

    # The scan runs until the iterator is closed. Close it before connecting:
    # connecting while scanning is less reliable.
    async with aclosing(central.scan()) as scan:
        found = await anext(scan)

    # Connect, and ask for the weight every 0.1 s, the timer every 0.2 s, and the battery every 20 s.
    intervals = EventIntervals(weight=0.1, timer=0.2, battery=20)
    async with await central.connect(found, intervals) as scale:

        async def show_weights() -> None:
            async for weight in scale.weight_updates():
                print(weight.value, weight.unit.value, weight.is_stable)

        async def watch_connection() -> None:
            async for state in scale.connection_states():
                if state == ConnectionState.disconnected(DisconnectReason.CONNECTION_LOST):
                    print("The scale went out of range or was switched off.")

        tasks = [asyncio.create_task(show_weights()), asyncio.create_task(watch_connection())]

        await scale.tare()
        await scale.start_timer()
        await asyncio.sleep(5)
        await scale.stop_timer()
        await scale.reset_timer()
        await scale.request_status()  # The answer arrives through status_updates().

        await asyncio.sleep(1)
    # Leaving "async with" disconnects, which ends every update stream and the tasks.
    await asyncio.gather(*tasks)


asyncio.run(main())
```

`timer_updates()`, `battery_updates()`, and `status_updates()` work like `weight_updates()`. Each one returns an async iterator that starts with the latest value and ends when the connection ends. The last `connection_states()` value, a disconnection, arrives before the iterators end. A subscriber that reads slowly receives the newest 64 values. `set_event_intervals()` changes the intervals later.

The weight is a `decimal.Decimal`, so that `2.6` is exactly the value the scale sent. The timer's `elapsed` is a number of seconds, with a resolution of 0.1 s, and its `state` is `READY`, `RUNNING`, `STOPPED`, or `None` when the scale does not report it.

Keep one `AcaiaCentral` for as long as the application uses scales, and use it from one event loop. Call `disconnect()`, or use the scale with `async with`, when it is no longer needed: the SDK does not close a connection when the `AcaiaScale` object is no longer referenced. The commands raise `AcaiaError` with the kind `NOT_CONNECTED` after the connection has ended.

A command returns once it is queued, not when the scale has applied it. The scale does not confirm commands: the update streams show when a command has taken effect, for example a weight near zero after `tare()`, or a timer in the ready state after `reset_timer()`. Disconnecting drops the commands that are still queued, so a command queued immediately before `disconnect()`, or before leaving `async with`, may not be written. When a command must reach the scale, wait for the update that shows it before disconnecting.

On Onyx and Pyxis2, the timer starts only from the ready state. To restart a stopped timer, call `reset_timer()` first, and then `start_timer()`. A scale can miss a timer command that directly follows another one, so the SDK writes each timer command at least 250 ms after the previous one. Umbra and Umbra Duo have no timer: `has_timer` is `False`, and the timer methods do nothing. A scale whose name begins with `ACAIAS` but not with `ACAIAS-P` is treated as Umbra.

A first connection attempt often fails on Linux and Windows, so the SDK makes a second one before `connect()` fails. Both attempts together take at most 10 seconds.

For diagnostics, `raw_packets()` delivers the bytes of every write and every notification, starting with the 64 most recent ones. It is for reading only: the SDK has no way to send bytes of your own.

## Errors

The SDK raises `AcaiaError`. Its `kind` says what went wrong, and `str(error)` is a sentence for the user.

| Kind | When |
| --- | --- |
| `BLUETOOTH_UNAVAILABLE` | Bluetooth cannot be used. `issue` is `POWERED_OFF`, `UNAUTHORIZED`, or `UNSUPPORTED`. `UNSUPPORTED` means there is no Bluetooth to use: no Bluetooth Low Energy adapter, or on Linux no BlueZ service or no D-Bus system socket. |
| `SCALE_NOT_FOUND` | The scale is not known. Connect to a scale that the current scan reported. |
| `CONNECTION_FAILED` | The connection could not be established. `scan()` also fails with this kind when the Bluetooth stack reports an error the SDK does not recognise, such as a BlueZ scan that is already in progress. Such errors often pass: try again. |
| `CONNECTION_TIMED_OUT` | The link did not open within 10 seconds. |
| `SERVICE_NOT_FOUND` | The device does not offer a service of the protocol. |
| `CONNECTION_LOST` | The scale stopped answering before the connection was ready. A later loss arrives through `connection_states()`. |
| `NOT_CONNECTED` | A command was sent after the connection ended. |

The SDK maps the errors of bleak and of the Bluetooth stacks to these kinds: BlueZ D-Bus errors on Linux, Core Bluetooth states on macOS, and Windows Runtime errors on Windows. The original error is the `__cause__` of the `AcaiaError`, and an error the SDK does not recognise is also logged as a warning on `acaia_sdk.bluetooth`. Cancelling the task that runs `scan()` or `connect()` raises `asyncio.CancelledError`, as usual in asyncio, and closes the link.

## Simulated scale

`AcaiaCentral.simulated()` returns a central that offers one simulated Onyx named `ACAIAM-O SIMULATED`. It needs no hardware and no permission, so it works on any operating system, in continuous integration, and in tests. The simulated scale carries a load that rises and holds in a repeating cycle, and it answers the tare, timer, and status request commands.

## Logging

The SDK logs through the standard `logging` module. The loggers are `acaia_sdk.central`, `acaia_sdk.session`, `acaia_sdk.bluetooth`, and `acaia_sdk.simulator`, under `acaia_sdk`. The SDK adds no handler of its own; to see its messages, configure logging in the application:

```python
import logging

logging.basicConfig(level=logging.INFO)
```

## Example application

The example is a command-line application. It scans, connects to the first scale it finds, shows the weight, the timer, and the battery level as they arrive, and sends the commands typed on the keyboard. `--simulated` runs it with the simulated scale. [`examples/README.md`](examples/README.md) describes how to run it.

## Tests

The tests run on any operating system and need no hardware. They include the shared test vectors in [`../protocol/vectors`](../protocol/vectors/), unit tests of the protocol logic with an injected clock, and tests against the simulated scale. Because they read the vectors, the tests are not part of the source distribution: run them from a checkout of the repository. With [uv](https://docs.astral.sh/uv/):

```sh
cd python
uv sync
uv run pytest --cov
uv run mypy
uv run ruff check
uv run ruff format --check
```

## Differences from the Swift SDK

The Python SDK follows the same protocol code and behaves like the Swift SDK. Its API follows Python conventions:

- Names are in `snake_case`: `weight_updates()`, `start_timer()`, `has_timer`.
- The update streams are methods that return async iterators. Each call is a subscriber of its own.
- The commands are async methods that return once the command is queued. As in the other SDKs, a command queued immediately before disconnecting may not be written.
- Errors are `AcaiaError` with an `AcaiaErrorKind`, instead of the `AcaiaError` enumeration. Bluetooth errors carry a `BluetoothIssue`.
- `DiscoveredScale.id` is a string: the Bluetooth address on Linux and Windows, and a UUID on macOS. `DiscoveredScale(id, name)` raises `ValueError` for a name that is not a supported scale.
- `EventIntervals` holds seconds as `float`, and `Weight.value` is a `decimal.Decimal`.
- `ConnectionState` is a value with `is_connected` and `reason`. Compare it with `ConnectionState.connected()` and `ConnectionState.disconnected(reason)`.
- A scale is closed with `disconnect()` or by leaving `async with`. Releasing the object does not close the connection.
- Logging goes to the `logging` module.
- A timer command that fails because the scale is not connected does not use up a value of the timer command counter.
