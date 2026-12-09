"""The seam between the SDK and the ways it reaches a scale: Bluetooth, or a simulated scale."""

from __future__ import annotations

from collections.abc import AsyncGenerator, AsyncIterator
from dataclasses import dataclass
from typing import Protocol


@dataclass(frozen=True)
class TransportDiscovery:
    """A device a transport found while scanning."""

    id: str
    """The identifier to pass to ``ScaleTransport.connect``."""

    name: str
    """The advertised name."""

    rssi: int | None
    """The signal strength in dBm, or ``None`` when it is not known."""


class ScaleLink(Protocol):
    """An open, two-way byte channel to one scale."""

    def incoming(self) -> AsyncIterator[bytes]:
        """The bytes the scale sends, one element per notification.

        The iterator ends when the link closes, whichever side closes it. Call it once.
        """
        ...

    async def write(self, data: bytes) -> None:
        """Write one command frame to the scale.

        Raises:
            AcaiaError: ``NOT_CONNECTED`` when the link is closed, ``CONNECTION_LOST`` when the
                write fails.
        """
        ...

    async def close(self) -> None:
        """Close the link. Closing a closed link does nothing."""
        ...


class ScaleTransport(Protocol):
    """Finds scales and opens links to them."""

    def scan(self) -> AsyncGenerator[TransportDiscovery, None]:
        """Scan for devices whose name is that of a supported scale.

        The scan runs until the consumer stops reading and closes the iterator. It raises
        ``AcaiaError`` when scanning is not possible.
        """
        ...

    async def connect(self, scale_id: str) -> ScaleLink:
        """Open a link to a device that a scan reported.

        Args:
            scale_id: The identifier from the discovery.

        Returns:
            A link that is ready to carry frames in both directions.

        Raises:
            AcaiaError: When the link cannot be opened.
        """
        ...
