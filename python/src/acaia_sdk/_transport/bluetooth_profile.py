"""The Bluetooth identifiers and limits of the protocol. See section 2 of the protocol."""

from __future__ import annotations

from collections.abc import Iterable
from dataclasses import dataclass

#: The Bluetooth base UUID, before and after the 16 bits of a short UUID.
_BASE_PREFIX = "0000"
_BASE_SUFFIX = "-0000-1000-8000-00805f9b34fb"

#: The number of hexadecimal digits of a 16-bit UUID.
_SHORT_UUID_LENGTH = 4


def full_uuid(value: str) -> str:
    """Expand a UUID to its 128-bit lowercase form.

    Args:
        value: Four hexadecimal digits, such as ``2A80``, or a 128-bit UUID in its usual form.

    Returns:
        The 128-bit UUID in lowercase. A 16-bit UUID is placed in the Bluetooth base UUID.
    """
    if len(value) == _SHORT_UUID_LENGTH:
        return f"{_BASE_PREFIX}{value}{_BASE_SUFFIX}".lower()
    return value.lower()


@dataclass(frozen=True)
class ScaleService:
    """One Bluetooth service a scale can offer, with the characteristics to use (section 2.2)."""

    service: str
    """The 128-bit UUID of the service, in lowercase."""

    notify: str
    """The characteristic the scale notifies on."""

    write: str
    """The characteristic the application writes to. One service uses the same one for both."""

    @classmethod
    def of(cls, service: str, notify: str, write: str) -> ScaleService:
        """Create a service from UUID strings of 16 or 128 bits."""
        return cls(full_uuid(service), full_uuid(notify), full_uuid(write))


#: The services of the protocol, in the order of the table. A scale offers one of them.
SERVICES: tuple[ScaleService, ...] = (
    ScaleService.of("1820", notify="2A80", write="2A80"),
    ScaleService.of(
        "49535343-FE7D-4AE5-8FA9-9FAFD205E455",
        notify="49535343-1E4D-4BD9-BA61-23C647249616",
        write="49535343-8841-43F4-A8D4-ECBE34729BB3",
    ),
    ScaleService.of(
        "0000FE40-CC7A-482A-984A-7F2ED5B3E58F",
        notify="0000FE42-8E22-4541-9D4C-21EDAE82ED19",
        write="0000FE41-8E22-4541-9D4C-21EDAE82ED19",
    ),
)

#: The longest time to wait for a link to open, over all attempts, in seconds.
CONNECT_TIMEOUT = 10.0

#: The most attempts to open a link. A first attempt often fails on Linux and Windows.
CONNECT_ATTEMPTS = 2

#: How long to wait after a failed attempt before the next one, in seconds.
CONNECT_RETRY_DELAY = 0.5


def select_service(offered: Iterable[str]) -> ScaleService | None:
    """Find the service to use among the services a device offers.

    The service is chosen by discovery, never by the name of the scale.

    Args:
        offered: The UUIDs of the services the device offers, of 16 or 128 bits.

    Returns:
        The first service of the table that the device offers, or ``None``.
    """
    offered_set = {full_uuid(uuid) for uuid in offered}
    return next((service for service in SERVICES if service.service in offered_set), None)
