"""A small command-line application that uses the Acaia SDK.

It scans, connects to the first scale it finds, shows the weight, the timer, and the battery
level as they arrive, and sends commands typed on the keyboard. Run it with ``--simulated`` to
use the simulated scale of the SDK instead of Bluetooth.
"""

from __future__ import annotations

import argparse
import asyncio
import logging
import sys
import threading
from collections.abc import AsyncIterator, Awaitable, Callable
from contextlib import aclosing, suppress
from dataclasses import dataclass, replace
from typing import TypeVar

from acaia_sdk import (
    AcaiaCentral,
    AcaiaError,
    AcaiaScale,
    ConnectionState,
    DiscoveredScale,
    EventIntervals,
    RawPacket,
    ScaleStatus,
    ScaleTimer,
    Weight,
)

T = TypeVar("T")

#: The commands, by the key typed before Enter.
HELP = """Commands (type a key, then Enter):
  t  tare          s  start timer     p  stop timer     r  reset timer
  i  status        h  help            q  quit"""

#: How often the readings line is refreshed, in seconds.
REFRESH_INTERVAL = 0.2


@dataclass(frozen=True)
class Readings:
    """The latest values the scale reported."""

    weight: Weight | None = None
    timer: ScaleTimer | None = None
    battery: int | None = None

    def line(self) -> str:
        """The readings as one line of text."""
        parts = [
            _format_weight(self.weight),
            _format_timer(self.timer),
            "battery --" if self.battery is None else f"battery {self.battery}%",
        ]
        return " | ".join(parts)


def _format_weight(weight: Weight | None) -> str:
    """A weight such as ``12.3 g (stable)``."""
    if weight is None:
        return "weight --"
    stability = "stable" if weight.is_stable else "changing"
    return f"{weight.value:>9} {weight.unit.value:<2} ({stability})"


def _format_timer(timer: ScaleTimer | None) -> str:
    """A timer such as ``1:05.3 running``."""
    if timer is None:
        return "timer --"
    minutes, seconds = divmod(timer.elapsed, 60)
    state = timer.state.value if timer.state is not None else "state unknown"
    return f"timer {int(minutes)}:{seconds:04.1f} {state}"


def _format_status(status: ScaleStatus) -> str:
    """A status such as ``status: battery 87%, unit g``."""
    unit = status.unit.value if status.unit is not None else "not reported"
    return f"status: battery {status.battery_percent}%, unit {unit}"


class Display:
    """Writes the readings line and the messages to the terminal."""

    def __init__(self) -> None:
        """Create a display. On a terminal, the readings line is redrawn in place."""
        self.readings = Readings()
        self.status_requested = False
        self._status: ScaleStatus | None = None
        self._interactive = sys.stdout.isatty()
        self._last_line = ""

    def message(self, text: str) -> None:
        """Write a message on a line of its own."""
        if self._interactive:
            sys.stdout.write("\r\033[K")
        print(text, flush=True)
        self._last_line = ""

    def show_status(self, status: ScaleStatus) -> None:
        """Write a status when it changed, or when it was asked for. Onyx sends one every second."""
        if status != self._status or self.status_requested:
            self.message(_format_status(status))
        self._status = status
        self.status_requested = False

    def refresh(self) -> None:
        """Write the readings line when it changed."""
        line = self.readings.line()
        if line == self._last_line:
            return
        self._last_line = line
        if self._interactive:
            sys.stdout.write(f"\r\033[K{line}")
            sys.stdout.flush()
        else:
            print(line, flush=True)


async def find_scale(central: AcaiaCentral, display: Display, timeout: float) -> DiscoveredScale:
    """Scan until a scale is found, and end the scan before returning it."""
    display.message(f"Scanning for {timeout:.0f} seconds...")
    async with aclosing(central.scan()) as scan:
        scale = await asyncio.wait_for(anext(scan), timeout)
    display.message(f"Found {scale.name} ({scale.id}), signal {scale.rssi} dBm")
    return scale


async def follow(stream: AsyncIterator[T], on_value: Callable[[T], None]) -> None:
    """Call ``on_value`` for every value of a stream, until it ends."""
    async for value in stream:
        on_value(value)


def start_following(scale: AcaiaScale, display: Display, *, raw: bool) -> list[asyncio.Task[None]]:
    """Start the tasks that read the update streams of the scale."""

    def set_weight(weight: Weight) -> None:
        display.readings = replace(display.readings, weight=weight)

    def set_timer(timer: ScaleTimer) -> None:
        display.readings = replace(display.readings, timer=timer)

    def set_battery(percent: int) -> None:
        display.readings = replace(display.readings, battery=percent)

    def show_state(state: ConnectionState) -> None:
        reason = f" ({state.reason.value})" if state.reason is not None else ""
        display.message(f"connection: {'connected' if state.is_connected else 'ended'}{reason}")

    def show_packet(packet: RawPacket) -> None:
        arrow = "TX" if packet.direction.value == "sent" else "RX"
        display.message(f"{arrow} {packet.hex_string}")

    loop = asyncio.get_running_loop()
    tasks = [
        loop.create_task(follow(scale.weight_updates(), set_weight)),
        loop.create_task(follow(scale.timer_updates(), set_timer)),
        loop.create_task(follow(scale.battery_updates(), set_battery)),
        loop.create_task(follow(scale.status_updates(), display.show_status)),
        loop.create_task(follow(scale.connection_states(), show_state)),
    ]
    if raw:
        tasks.append(loop.create_task(follow(scale.raw_packets(), show_packet)))
    return tasks


async def refresh_forever(display: Display) -> None:
    """Redraw the readings line a few times per second."""
    while True:
        display.refresh()
        await asyncio.sleep(REFRESH_INTERVAL)


def keyboard_lines() -> asyncio.Queue[str | None]:
    """Read lines from standard input on a background thread. ``None`` marks the end of input."""
    loop = asyncio.get_running_loop()
    lines: asyncio.Queue[str | None] = asyncio.Queue()

    def read() -> None:
        for line in sys.stdin:
            loop.call_soon_threadsafe(lines.put_nowait, line.strip().lower())
        loop.call_soon_threadsafe(lines.put_nowait, None)

    # A daemon thread does not keep the program alive while it waits for input.
    threading.Thread(target=read, name="keyboard", daemon=True).start()
    return lines


def commands_for(scale: AcaiaScale) -> dict[str, Callable[[], Awaitable[None]]]:
    """The SDK call for each key."""
    return {
        "t": scale.tare,
        "s": scale.start_timer,
        "p": scale.stop_timer,
        "r": scale.reset_timer,
        "i": scale.request_status,
    }


async def run_commands(scale: AcaiaScale, display: Display) -> bool:
    """Send the commands typed on the keyboard, until quit, end of input, or disconnection.

    Returns:
        ``True`` when the session should end: quit was typed or a command failed. ``False``
        at the end of input or after the disconnection.
    """
    commands = commands_for(scale)
    lines = keyboard_lines()
    while scale.is_connected:
        key = await lines.get()
        if key is None:
            return False
        if key == "q":
            return True
        if key == "h":
            display.message(HELP)
        elif key in commands:
            display.status_requested = display.status_requested or key == "i"
            try:
                await commands[key]()
            except AcaiaError as error:
                display.message(f"command failed: {error}")
                return True
        elif key:
            display.message(f"unknown command {key!r}; type h for help")
    return False


async def read_commands(scale: AcaiaScale, display: Display, *, timed: bool) -> None:
    """Read commands, and return when they end the session.

    Quit always ends the session. The end of input ends it too, unless the session is timed:
    then the commands stop, and the session runs until the time is up or the connection ends.
    """
    if await run_commands(scale, display) or not timed:
        return
    await asyncio.get_running_loop().create_future()


async def wait_until_disconnected(scale: AcaiaScale) -> None:
    """Return when the connection ends."""
    async for state in scale.connection_states():
        if not state.is_connected:
            return


async def session(scale: AcaiaScale, display: Display, args: argparse.Namespace) -> None:
    """Show the readings and send commands until the session ends."""
    display.message(f"Connected to {scale.name}. Timer: {'yes' if scale.has_timer else 'no'}.")
    display.message(HELP)
    tasks = [
        *start_following(scale, display, raw=args.raw),
        asyncio.create_task(refresh_forever(display)),
    ]
    ending = [
        asyncio.create_task(read_commands(scale, display, timed=args.duration is not None)),
        asyncio.create_task(wait_until_disconnected(scale)),
    ]
    try:
        await asyncio.wait(ending, timeout=args.duration, return_when=asyncio.FIRST_COMPLETED)
    finally:
        for task in [*tasks, *ending]:
            task.cancel()
        display.refresh()
        display.message("Disconnecting...")


async def main(args: argparse.Namespace) -> int:
    """Scan, connect, and run a session. Return the exit status."""
    display = Display()
    central = AcaiaCentral.simulated() if args.simulated else AcaiaCentral()
    intervals = EventIntervals(weight=args.weight_interval, timer=args.timer_interval)
    try:
        found = await find_scale(central, display, args.scan_timeout)
        display.message(f"Connecting to {found.name}...")
        async with await central.connect(found, intervals) as scale:
            await session(scale, display, args)
    except AcaiaError as error:
        display.message(f"error ({error.kind.value}): {error}")
        return 1
    except (TimeoutError, asyncio.TimeoutError):
        display.message("No scale found. Is it switched on and nearby?")
        return 1
    display.message("Disconnected.")
    return 0


def parse_arguments(argv: list[str] | None = None) -> argparse.Namespace:
    """Read the command-line arguments."""
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0] if __doc__ else None)
    parser.add_argument("--simulated", action="store_true", help="use the simulated scale")
    parser.add_argument("--scan-timeout", type=float, default=15.0, help="seconds to scan")
    parser.add_argument("--weight-interval", type=float, default=0.1, help="seconds")
    parser.add_argument("--timer-interval", type=float, default=0.2, help="seconds")
    parser.add_argument("--duration", type=float, help="disconnect after this many seconds")
    parser.add_argument("--raw", action="store_true", help="print every raw packet")
    parser.add_argument("-v", "--verbose", action="store_true", help="print the SDK's log")
    return parser.parse_args(argv)


if __name__ == "__main__":
    arguments = parse_arguments()
    logging.basicConfig(
        level=logging.INFO if arguments.verbose else logging.WARNING,
        format="%(asctime)s %(name)s %(levelname)s %(message)s",
    )
    with suppress(KeyboardInterrupt):
        sys.exit(asyncio.run(main(arguments)))
