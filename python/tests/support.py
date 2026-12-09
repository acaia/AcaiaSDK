"""Test doubles and helpers shared by the tests."""

from __future__ import annotations

import asyncio
import json
from collections.abc import AsyncGenerator, AsyncIterator
from pathlib import Path
from typing import TypeVar, cast

from acaia_sdk import DiscoveredScale, EventIntervals
from acaia_sdk._session.core import SessionTiming
from acaia_sdk._transport.base import ScaleLink, TransportDiscovery
from acaia_sdk.errors import AcaiaError, AcaiaErrorKind
from acaia_sdk.scale import AcaiaScale

T = TypeVar("T")

#: The shared test vectors, at the root of the repository.
VECTORS = Path(__file__).resolve().parents[2] / "protocol" / "vectors"

#: An event message from Onyx: 2.6 g, stable, and a timer at zero in the ready state.
ONYX_EVENT = bytes.fromhex("EF DD 0C 0D 05 1A 00 00 00 01 0C 07 00 00 00 00 2F 11")

#: An event message from Onyx with a running timer at one second.
ONYX_EVENT_RUNNING = bytes.fromhex("EF DD 0C 0D 05 1E 00 00 00 01 0C 07 00 01 00 01 35 11")


def hex_bytes(text: str) -> bytes:
    """Parse bytes written as in the vectors: ``EF DD 0C``."""
    return bytes.fromhex(text)


def load_cases(name: str) -> list[dict[str, object]]:
    """Load the cases of one vector file."""
    document = json.loads((VECTORS / f"{name}.json").read_text(encoding="utf-8"))
    return cast("list[dict[str, object]]", document["cases"])


async def settle() -> None:
    """Let every task that is ready run until it waits again."""
    for _ in range(50):
        await asyncio.sleep(0)


class ManualClock:
    """A clock that moves only when a test advances it. Times are in milliseconds."""

    def __init__(self, start: int = 0) -> None:
        """Create a clock at ``start``."""
        self._now = start
        self._sleepers: list[tuple[int, asyncio.Future[None]]] = []

    def now(self) -> int:
        """The current time."""
        return self._now

    async def sleep_until(self, deadline: int) -> None:
        """Wait until the clock reaches ``deadline``."""
        if deadline <= self._now:
            await asyncio.sleep(0)
            return
        waiter = asyncio.get_running_loop().create_future()
        entry = (deadline, waiter)
        self._sleepers.append(entry)
        try:
            await waiter
        finally:
            if entry in self._sleepers:
                self._sleepers.remove(entry)

    async def advance(self, milliseconds: int, step: int = 10) -> None:
        """Move the clock forward in steps, letting the tasks run at each step."""
        target = self._now + milliseconds
        await settle()
        while self._now < target:
            self._now = min(self._now + step, target)
            for deadline, waiter in list(self._sleepers):
                if deadline <= self._now and not waiter.done():
                    waiter.set_result(None)
            await settle()


class FakeLink:
    """A link whose notifications a test pushes, and which records the writes."""

    def __init__(self, clock: ManualClock) -> None:
        """Create an open link."""
        self._clock = clock
        self._received: asyncio.Queue[bytes | None] = asyncio.Queue()
        self.writes: list[tuple[int, bytes]] = []
        self.fail_writes = False
        self.close_count = 0

    def push(self, data: bytes) -> None:
        """Deliver one notification."""
        self._received.put_nowait(data)

    def drop(self) -> None:
        """End the link from the scale's side."""
        self._received.put_nowait(None)

    def written(self) -> list[bytes]:
        """The bytes of every write, in order."""
        return [data for _, data in self.writes]

    async def incoming(self) -> AsyncIterator[bytes]:
        """The pushed notifications, until the link ends."""
        while (data := await self._received.get()) is not None:
            yield data

    async def write(self, data: bytes) -> None:
        """Record a write, or fail it."""
        if self.fail_writes:
            raise AcaiaError(AcaiaErrorKind.CONNECTION_LOST)
        self.writes.append((self._clock.now(), data))

    async def close(self) -> None:
        """Close the link."""
        self.close_count += 1
        self._received.put_nowait(None)


class FakeTransport:
    """A transport that reports given discoveries and opens given links."""

    def __init__(
        self, discoveries: list[TransportDiscovery], link: ScaleLink | None = None
    ) -> None:
        """Create the transport."""
        self.discoveries = discoveries
        self.link = link
        self.scan_error: AcaiaError | None = None
        self.scan_closed = False

    async def scan(self) -> AsyncGenerator[TransportDiscovery, None]:
        """Report the discoveries, then end."""
        try:
            if self.scan_error is not None:
                raise self.scan_error
            for discovery in self.discoveries:
                yield discovery
        finally:
            self.scan_closed = True

    async def connect(self, scale_id: str) -> ScaleLink:
        """Return the link, or fail when there is none."""
        if self.link is None or scale_id not in {d.id for d in self.discoveries}:
            raise AcaiaError(AcaiaErrorKind.SCALE_NOT_FOUND)
        return self.link


def make_scale(
    clock: ManualClock,
    name: str = "ACAIAM-O1A2B",
    *,
    timing: SessionTiming | None = None,
) -> tuple[AcaiaScale, FakeLink]:
    """Create a scale on a fake link, not yet started."""
    link = FakeLink(clock)
    scale = AcaiaScale(
        DiscoveredScale("AA:BB", name),
        link,
        timing=timing or SessionTiming(),
        clock=clock,
        intervals=EventIntervals(),
    )
    return scale, link


async def connected_scale(
    clock: ManualClock, name: str = "ACAIAM-O1A2B", frame: bytes = ONYX_EVENT
) -> tuple[AcaiaScale, FakeLink]:
    """Create a scale on a fake link and run its connection sequence."""
    scale, link = make_scale(clock, name)
    start = asyncio.get_running_loop().create_task(scale._start())
    await settle()
    link.push(frame)
    await clock.advance(150)
    await start
    return scale, link


async def first(stream: AsyncIterator[T], timeout: float = 2.0) -> T:
    """The next value of a stream, or a failure after ``timeout`` seconds."""
    return await asyncio.wait_for(anext(stream), timeout)
