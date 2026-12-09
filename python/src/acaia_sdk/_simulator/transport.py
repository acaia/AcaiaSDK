"""A transport that offers one simulated Onyx and needs no hardware."""

from __future__ import annotations

import asyncio
import logging
import uuid
from collections.abc import AsyncGenerator, AsyncIterator, Callable

from acaia_sdk._session.clock import SessionClock, SystemClock
from acaia_sdk._simulator.core import SimulatedScaleCore
from acaia_sdk._transport.base import ScaleLink, TransportDiscovery
from acaia_sdk.errors import AcaiaError, AcaiaErrorKind

_log = logging.getLogger("acaia_sdk.simulator")

#: The name the simulated scale advertises.
SCALE_NAME = "ACAIAM-O SIMULATED"

#: The signal strength the simulated scale reports, in dBm.
_RSSI = -50

#: The length of one cycle of the simulated pour, in milliseconds.
POUR_CYCLE = 20_000

#: The time in the cycle at which the load starts and stops rising, in milliseconds.
POUR_START = 2_000
POUR_END = 12_000

#: The load at the end of the pour, in tenths of a gram.
FULL_LOAD = 1_800

#: How often the link asks the simulated scale for notifications, in milliseconds.
_STEP_INTERVAL = 20


def pour_load(elapsed: int) -> int:
    """The load the simulated scale carries over time: a repeating pour.

    The platform is empty, then the load rises at a constant rate, then it holds. At the end of
    the cycle the load returns to zero, as if the cup were removed.

    Args:
        elapsed: The time since the simulation started, in milliseconds.

    Returns:
        The load in tenths of a gram.
    """
    position = max(elapsed, 0) % POUR_CYCLE
    if position <= POUR_START:
        return 0
    if position >= POUR_END:
        return FULL_LOAD
    return FULL_LOAD * (position - POUR_START) // (POUR_END - POUR_START)


class SimulatedTransport:
    """A transport that offers one simulated Onyx and needs no hardware."""

    def __init__(
        self, clock: SessionClock | None = None, load: Callable[[int], int] = pour_load
    ) -> None:
        """Create the transport.

        Args:
            clock: The clock the simulated scale runs on.
            load: The load in tenths of a gram, as a function of the time since the link opened.
        """
        self._clock = clock or SystemClock()
        self._load = load
        self._discovery = TransportDiscovery(str(uuid.uuid4()), SCALE_NAME, _RSSI)

    async def scan(self) -> AsyncGenerator[TransportDiscovery, None]:
        """Report the simulated scale. See ``ScaleTransport.scan``."""
        yield self._discovery
        # Like a real scan, the iterator stays open until the consumer stops reading.
        await asyncio.Event().wait()

    async def connect(self, scale_id: str) -> ScaleLink:
        """Open a link to the simulated scale. See ``ScaleTransport.connect``."""
        if scale_id != self._discovery.id:
            raise AcaiaError(AcaiaErrorKind.SCALE_NOT_FOUND)
        link = SimulatedLink(self._clock, self._load)
        link.start()
        return link


class SimulatedLink:
    """A link to a simulated scale that runs on a clock."""

    def __init__(self, clock: SessionClock, load: Callable[[int], int]) -> None:
        """Create a closed link. Call ``start()`` to open it.

        Args:
            clock: The clock the simulated scale runs on.
            load: The load in tenths of a gram, as a function of the time since the link opened.
        """
        self.scale = SimulatedScaleCore()
        self._clock = clock
        self._load = load
        self._received: asyncio.Queue[bytes | None] = asyncio.Queue()
        self._opened_at = 0
        self._runner: asyncio.Task[None] | None = None

    def start(self) -> None:
        """Open the link. Call it on the event loop."""
        if self._runner is not None:
            return
        self._opened_at = self._clock.now()
        self._runner = asyncio.get_running_loop().create_task(self._run())
        _log.info("simulated link opened")

    async def _run(self) -> None:
        """Move the simulated scale forward in small steps and deliver its notifications."""
        while True:
            await self._clock.sleep_until(self._clock.now() + _STEP_INTERVAL)
            now = self._clock.now()
            self.scale.set_load(self._load(now - self._opened_at))
            for notification in self.scale.advance(now):
                self._received.put_nowait(notification)

    async def incoming(self) -> AsyncIterator[bytes]:
        """The bytes the simulated scale sends. See ``ScaleLink.incoming``."""
        while True:
            data = await self._received.get()
            if data is None:
                return
            yield data

    async def write(self, data: bytes) -> None:
        """Pass one write to the simulated scale. See ``ScaleLink.write``."""
        if self._runner is None:
            raise AcaiaError(AcaiaErrorKind.NOT_CONNECTED)
        self.scale.receive(data, self._clock.now())

    async def close(self) -> None:
        """Close the link. See ``ScaleLink.close``."""
        runner, self._runner = self._runner, None
        if runner is None:
            return
        runner.cancel()
        self._received.put_nowait(None)
        _log.info("simulated link closed")
