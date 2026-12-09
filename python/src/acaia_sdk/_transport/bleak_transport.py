"""The transport that reaches scales over Bluetooth Low Energy, through bleak.

Bleak runs on Linux (BlueZ over D-Bus), macOS (Core Bluetooth), and Windows (Windows Runtime).
It calls back on the event loop, so all state here is used from the loop's thread only.
"""

from __future__ import annotations

import asyncio
import logging
from collections.abc import AsyncGenerator, AsyncIterator, Callable

from bleak import BleakClient, BleakScanner
from bleak.backends.characteristic import BleakGATTCharacteristic
from bleak.backends.device import BLEDevice
from bleak.backends.scanner import AdvertisementData

from acaia_sdk._transport.base import ScaleLink, TransportDiscovery
from acaia_sdk._transport.bleak_errors import BLUETOOTH_ERRORS, Operation, acaia_error
from acaia_sdk._transport.bluetooth_profile import (
    CONNECT_ATTEMPTS,
    CONNECT_RETRY_DELAY,
    CONNECT_TIMEOUT,
    SERVICES,
    ScaleService,
    select_service,
)
from acaia_sdk._transport.connection_attempts import ConnectionAttemptPolicy, run_attempts
from acaia_sdk.errors import AcaiaError, AcaiaErrorKind

_log = logging.getLogger("acaia_sdk.bluetooth")

#: The property of a characteristic that allows writes without response.
_WRITE_WITHOUT_RESPONSE = "write-without-response"

#: The attempts to open a link.
_POLICY = ConnectionAttemptPolicy(
    attempts=CONNECT_ATTEMPTS, retry_delay=CONNECT_RETRY_DELAY, timeout=CONNECT_TIMEOUT
)


class BleakTransport:
    """Finds scales and opens links to them over Bluetooth Low Energy."""

    def __init__(self, accepts: Callable[[str], bool]) -> None:
        """Create the transport.

        Args:
            accepts: Returns ``True`` for the advertised names to report.
        """
        self._accepts = accepts
        self._discovered: dict[str, BLEDevice] = {}
        self._links: dict[str, BleakLink] = {}

    async def scan(self) -> AsyncGenerator[TransportDiscovery, None]:
        """Scan for devices whose name is accepted. See ``ScaleTransport.scan``."""
        found: asyncio.Queue[TransportDiscovery] = asyncio.Queue()

        def on_advertisement(device: BLEDevice, advertisement: AdvertisementData) -> None:
            # Some advertisements omit the name. The system then offers the name it last saw.
            name = advertisement.local_name or device.name
            if not name or not self._accepts(name):
                return
            self._discovered[device.address] = device
            found.put_nowait(TransportDiscovery(device.address, name, advertisement.rssi))

        # Scales are recognised by name, so the scan cannot filter by service.
        scanner = BleakScanner(detection_callback=on_advertisement)
        try:
            await scanner.start()
        except BLUETOOTH_ERRORS as error:
            _log.error("cannot scan: %r", error)
            raise acaia_error(error, Operation.SCAN) from error
        _log.info("scan started")
        try:
            while True:
                yield await found.get()
        finally:
            await _stop(scanner)

    async def connect(self, scale_id: str) -> ScaleLink:
        """Open a link to a device that a scan reported. See ``ScaleTransport.connect``."""
        device = self._discovered.get(scale_id)
        if device is None:
            raise AcaiaError(AcaiaErrorKind.SCALE_NOT_FOUND)
        if scale_id in self._links:
            raise AcaiaError(AcaiaErrorKind.CONNECTION_FAILED)
        _log.info("connecting to %s", scale_id)

        async def attempt(time_left: float) -> BleakLink:
            link = BleakLink(device, timeout=time_left, on_closed=self._forget)
            await link.open()
            return link

        link = await run_attempts(attempt, _POLICY)
        if not link.is_closed:
            self._links[scale_id] = link
        return link

    def _forget(self, link: BleakLink) -> None:
        """Remove a link that closed, unless a newer link to the same device replaced it."""
        if self._links.get(link.address) is link:
            del self._links[link.address]


async def _stop(scanner: BleakScanner) -> None:
    """Stop a scan. A failure is logged: the scan is over either way."""
    try:
        await scanner.stop()
    except BLUETOOTH_ERRORS as error:
        _log.warning("stopping the scan failed: %r", error)
    else:
        _log.info("scan stopped")


class BleakLink:
    """A link to one scale over a bleak client."""

    def __init__(
        self, device: BLEDevice, *, timeout: float, on_closed: Callable[[BleakLink], None]
    ) -> None:
        """Create a closed link. Call ``open()`` to open it.

        Args:
            device: The device a scan reported.
            timeout: The longest time to wait for the connection, in seconds.
            on_closed: Called once when the link closes, whichever side closes it.
        """
        self.address = device.address
        self._on_closed = on_closed
        self._received: asyncio.Queue[bytes | None] = asyncio.Queue()
        self._is_closed = False
        self._write_characteristic: BleakGATTCharacteristic | None = None
        self._with_response = False
        self._client = BleakClient(
            device,
            disconnected_callback=self._on_disconnected,
            services=[service.service for service in SERVICES],
            timeout=timeout,
            # Read the services from the scale, not from the cache of Windows.
            winrt={"use_cached_services": False},
        )

    @property
    def is_closed(self) -> bool:
        """Whether the link has closed."""
        return self._is_closed

    async def open(self) -> None:
        """Connect, find the service of the protocol, and enable notifications.

        Raises:
            AcaiaError: When the link cannot be opened. The connection is closed first.
        """
        try:
            await self._client.connect()
            notify, write = self._characteristics()
            self._write_characteristic = write
            self._with_response = _WRITE_WITHOUT_RESPONSE not in write.properties
            await self._client.start_notify(notify, self._on_notification)
        except BaseException as error:
            await self._disconnect()
            if isinstance(error, BLUETOOTH_ERRORS):
                raise acaia_error(error, Operation.CONNECT) from error
            raise
        _log.info("link to %s is open", self.address)

    def _characteristics(self) -> tuple[BleakGATTCharacteristic, BleakGATTCharacteristic]:
        """Find the notify and write characteristics of the service the scale offers.

        Raises:
            AcaiaError: ``SERVICE_NOT_FOUND`` when the scale offers none of the services.
        """
        services = self._client.services
        match: ScaleService | None = select_service(service.uuid for service in services)
        gatt = services.get_service(match.service) if match is not None else None
        if match is None or gatt is None:
            raise AcaiaError(AcaiaErrorKind.SERVICE_NOT_FOUND)
        notify = gatt.get_characteristic(match.notify)
        write = gatt.get_characteristic(match.write)
        if notify is None or write is None:
            raise AcaiaError(AcaiaErrorKind.SERVICE_NOT_FOUND)
        return notify, write

    async def incoming(self) -> AsyncIterator[bytes]:
        """The bytes the scale sends, one element per notification. See ``ScaleLink.incoming``."""
        while True:
            data = await self._received.get()
            if data is None:
                return
            yield data

    async def write(self, data: bytes) -> None:
        """Write one command frame to the scale. See ``ScaleLink.write``."""
        characteristic = self._write_characteristic
        if self._is_closed or characteristic is None:
            raise AcaiaError(AcaiaErrorKind.NOT_CONNECTED)
        try:
            await self._client.write_gatt_char(characteristic, data, response=self._with_response)
        except BLUETOOTH_ERRORS as error:
            raise acaia_error(error, Operation.WRITE) from error

    async def close(self) -> None:
        """Close the link. See ``ScaleLink.close``."""
        if self._mark_closed():
            await self._disconnect()

    def _on_notification(self, _characteristic: BleakGATTCharacteristic, data: bytearray) -> None:
        """Pass the value of one notification to ``incoming``."""
        if not self._is_closed:
            self._received.put_nowait(bytes(data))

    def _on_disconnected(self, _client: BleakClient) -> None:
        """End the link when the connection dropped."""
        if self._mark_closed():
            _log.error("connection to %s ended", self.address)

    def _mark_closed(self) -> bool:
        """Mark the link as closed and end ``incoming``. Return ``False`` if it already was."""
        if self._is_closed:
            return False
        self._is_closed = True
        self._received.put_nowait(None)
        self._on_closed(self)
        return True

    async def _disconnect(self) -> None:
        """Disconnect the client. A failure is logged: the link is closed either way."""
        try:
            await self._client.disconnect()
        except BLUETOOTH_ERRORS as error:
            _log.warning("disconnecting from %s failed: %r", self.address, error)
