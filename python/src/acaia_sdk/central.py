"""Finds Acaia scales and connects to them."""

from __future__ import annotations

import logging
from collections.abc import AsyncGenerator
from contextlib import aclosing

from acaia_sdk._protocol.scale_model import model_for_name
from acaia_sdk._session.clock import SessionClock, SystemClock
from acaia_sdk._session.core import SessionTiming
from acaia_sdk._simulator.transport import SimulatedTransport
from acaia_sdk._transport.base import ScaleTransport
from acaia_sdk.errors import AcaiaError
from acaia_sdk.models import DiscoveredScale, EventIntervals
from acaia_sdk.scale import AcaiaScale

_log = logging.getLogger("acaia_sdk.central")


def _is_supported_name(name: str) -> bool:
    """Whether an advertised name is that of a supported scale."""
    return model_for_name(name) is not None


class AcaiaCentral:
    """Finds Acaia scales and connects to them.

    ``AcaiaCentral()`` uses Bluetooth through bleak. ``AcaiaCentral.simulated()`` offers one
    simulated Onyx and needs no hardware. Create one instance and keep it for as long as the
    application uses scales. Use it from one asyncio event loop.
    """

    def __init__(self) -> None:
        """Create a central that uses Bluetooth."""
        # Imported here so that the simulated scale works where bleak cannot load a backend.
        from acaia_sdk._transport.bleak_transport import BleakTransport  # noqa: PLC0415

        self._setup(BleakTransport(_is_supported_name), SessionTiming(), SystemClock())

    def _setup(self, transport: ScaleTransport, timing: SessionTiming, clock: SessionClock) -> None:
        """Set the transport, the time constants, and the clock of the sessions."""
        self._transport = transport
        self._timing = timing
        self._clock = clock

    @classmethod
    def _create(
        cls,
        transport: ScaleTransport,
        timing: SessionTiming | None = None,
        clock: SessionClock | None = None,
    ) -> AcaiaCentral:
        """Create a central on a given transport. For the SDK and its tests."""
        central = cls.__new__(cls)
        central._setup(transport, timing or SessionTiming(), clock or SystemClock())
        return central

    @classmethod
    def simulated(cls) -> AcaiaCentral:
        """Create a central that offers one simulated Onyx and needs no hardware.

        Use it in tests, in demonstrations, and on computers without Bluetooth. The simulated
        scale carries a load that rises and holds in a repeating cycle, and it answers the tare,
        timer, and status request commands.

        Returns:
            The central.
        """
        return cls._create(SimulatedTransport())

    async def scan(self) -> AsyncGenerator[DiscoveredScale, None]:
        """Scan for supported scales.

        The scan starts at the first iteration and runs until the iterator is closed. A scale
        can be reported more than once. Close the iterator before connecting, for example with
        ``contextlib.aclosing``: connecting while scanning is less reliable.

        Yields:
            The scales found.

        Raises:
            AcaiaError: ``BLUETOOTH_UNAVAILABLE`` when Bluetooth cannot be used, and
                ``CONNECTION_FAILED`` when the scan fails for another reason, which may pass.
        """
        _log.info("scan started")
        try:
            async with aclosing(self._transport.scan()) as discoveries:
                async for discovery in discoveries:
                    if _is_supported_name(discovery.name):
                        yield DiscoveredScale(discovery.id, discovery.name, discovery.rssi)
        except AcaiaError as error:
            _log.error("scan failed: %r", error)
            raise
        finally:
            _log.info("scan ended")

    async def connect(
        self, scale: DiscoveredScale, intervals: EventIntervals | None = None
    ) -> AcaiaScale:
        """Connect to a scale and wait until it sends data.

        Args:
            scale: A scale that ``scan()`` reported.
            intervals: How often the scale reports the weight, the timer, and the battery level.
                ``AcaiaScale.set_event_intervals()`` changes them later.

        Returns:
            The connected scale.

        Raises:
            AcaiaError: When the connection cannot be established.
            asyncio.CancelledError: When the task is cancelled.
        """
        _log.info("connecting to %s", scale.name)
        try:
            link = await self._transport.connect(scale.id)
            connected = AcaiaScale(
                scale,
                link,
                timing=self._timing,
                clock=self._clock,
                intervals=intervals or EventIntervals(),
            )
            await connected._start()
        except AcaiaError as error:
            _log.error("connecting to %s failed: %r", scale.name, error)
            raise
        return connected
