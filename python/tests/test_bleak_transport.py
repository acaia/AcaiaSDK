"""The bleak transport and its error mapping, with fakes in place of bleak's scanner and client.

No Bluetooth hardware is used. The fakes follow the parts of bleak's API the transport calls.
"""

from __future__ import annotations

import asyncio
import logging
from collections.abc import Callable
from contextlib import aclosing
from typing import ClassVar

import pytest
from bleak.backends.device import BLEDevice
from bleak.backends.scanner import AdvertisementData
from bleak.exc import (
    BleakBluetoothNotAvailableError,
    BleakBluetoothNotAvailableReason,
    BleakDBusError,
    BleakDeviceNotFoundError,
    BleakError,
)

from acaia_sdk import AcaiaError, AcaiaErrorKind, BluetoothIssue
from acaia_sdk._protocol.scale_model import model_for_name
from acaia_sdk._transport import bleak_transport
from acaia_sdk._transport.bleak_errors import Operation, acaia_error
from acaia_sdk._transport.bleak_transport import BleakTransport
from acaia_sdk._transport.bluetooth_profile import SERVICES, ScaleService
from tests.support import settle


class FakeCharacteristic:
    """A GATT characteristic with its UUID and properties."""

    def __init__(self, uuid: str, properties: list[str]) -> None:
        """Create the characteristic."""
        self.uuid = uuid
        self.properties = properties


class FakeService:
    """A GATT service with its characteristics."""

    def __init__(
        self, service: ScaleService, properties: list[str], *, complete: bool = True
    ) -> None:
        """Create the service of the protocol, or one that lacks its write characteristic."""
        self.uuid = service.service
        uuids = {service.notify, service.write} if complete else {service.notify}
        self.characteristics = {uuid: FakeCharacteristic(uuid, properties) for uuid in uuids}

    def get_characteristic(self, uuid: str) -> FakeCharacteristic | None:
        """The characteristic with a UUID."""
        return self.characteristics.get(uuid)


class FakeServices:
    """The services a device offers."""

    def __init__(self, services: list[FakeService]) -> None:
        """Create the collection."""
        self._services = services

    def __iter__(self) -> object:
        """Iterate over the services."""
        return iter(self._services)

    def get_service(self, uuid: str) -> FakeService | None:
        """The service with a UUID."""
        return next((s for s in self._services if s.uuid == uuid), None)


class FakeClient:
    """Stands in for ``BleakClient``."""

    connect_errors: ClassVar[list[BaseException]] = []
    offered: ClassVar[list[FakeService]] = []
    instances: ClassVar[list[FakeClient]] = []

    def __init__(
        self,
        device: BLEDevice,
        disconnected_callback: Callable[[FakeClient], None],
        services: list[str],
        timeout: float,
        winrt: dict[str, bool],
    ) -> None:
        """Record the arguments."""
        self.device = device
        self.disconnected_callback = disconnected_callback
        self.filter = services
        self.timeout = timeout
        self.winrt = winrt
        self.services = FakeServices(FakeClient.offered)
        self.notify: Callable[[object, bytearray], None] | None = None
        self.writes: list[tuple[bytes, bool]] = []
        self.write_error: BaseException | None = None
        self.disconnect_error: BaseException | None = None
        self.disconnect_count = 0
        FakeClient.instances.append(self)

    async def connect(self) -> None:
        """Fail with the next error, if any."""
        if FakeClient.connect_errors:
            raise FakeClient.connect_errors.pop(0)

    async def start_notify(
        self, _characteristic: FakeCharacteristic, callback: Callable[[object, bytearray], None]
    ) -> None:
        """Keep the notification callback."""
        self.notify = callback

    async def write_gatt_char(
        self, _characteristic: FakeCharacteristic, data: bytes, *, response: bool
    ) -> None:
        """Record a write, or fail it."""
        if self.write_error is not None:
            raise self.write_error
        self.writes.append((data, response))

    async def disconnect(self) -> None:
        """Count the disconnections, or fail."""
        self.disconnect_count += 1
        if self.disconnect_error is not None:
            raise self.disconnect_error


class FakeScanner:
    """Stands in for ``BleakScanner``."""

    start_error: ClassVar[BaseException | None] = None
    stop_error: ClassVar[BaseException | None] = None
    instances: ClassVar[list[FakeScanner]] = []

    def __init__(self, detection_callback: Callable[[BLEDevice, AdvertisementData], None]) -> None:
        """Keep the callback."""
        self.callback = detection_callback
        self.stopped = False
        FakeScanner.instances.append(self)

    async def start(self) -> None:
        """Start, or fail."""
        if FakeScanner.start_error is not None:
            raise FakeScanner.start_error

    async def stop(self) -> None:
        """Stop, or fail."""
        self.stopped = True
        if FakeScanner.stop_error is not None:
            raise FakeScanner.stop_error

    def advertise(self, address: str, local_name: str | None, device_name: str | None) -> None:
        """Report one advertisement."""
        device = BLEDevice(address, device_name, None)
        data = AdvertisementData(local_name, {}, {}, [], None, -61, ())
        self.callback(device, data)


@pytest.fixture(autouse=True)
def fakes(monkeypatch: pytest.MonkeyPatch) -> None:
    """Replace bleak's scanner and client, and reset the fakes."""
    monkeypatch.setattr(bleak_transport, "BleakScanner", FakeScanner)
    monkeypatch.setattr(bleak_transport, "BleakClient", FakeClient)
    FakeScanner.start_error = None
    FakeScanner.stop_error = None
    FakeScanner.instances = []
    FakeClient.connect_errors = []
    FakeClient.offered = [FakeService(SERVICES[1], ["notify", "write-without-response"])]
    FakeClient.instances = []


def transport() -> BleakTransport:
    """A transport that accepts the names of supported scales."""
    return BleakTransport(lambda name: model_for_name(name) is not None)


async def discovered(subject: BleakTransport, name: str = "PEARL-1") -> str:
    """Scan, report one scale, and return its identifier. The scan ends before returning."""
    async with aclosing(subject.scan()) as scan:
        pending = asyncio.ensure_future(anext(scan))
        await settle()
        FakeScanner.instances[-1].advertise("AA:01", None, "Phone")
        FakeScanner.instances[-1].advertise("AA:02", name, None)
        found = await asyncio.wait_for(pending, 1)
    assert FakeScanner.instances[-1].stopped
    return found.id


class TestScan:
    """Scanning through bleak."""

    async def test_reports_supported_names_only(self) -> None:
        """An advertisement with another name is skipped; the name can come from the device."""
        subject = transport()
        assert await discovered(subject) == "AA:02"

    async def test_bluetooth_off(self) -> None:
        """Bluetooth switched off ends the scan with POWERED_OFF."""
        FakeScanner.start_error = BleakBluetoothNotAvailableError(
            "off", BleakBluetoothNotAvailableReason.POWERED_OFF
        )
        with pytest.raises(AcaiaError) as raised:
            await discovered(transport())
        assert raised.value.issue is BluetoothIssue.POWERED_OFF

    async def test_failed_stop_is_logged(self, caplog: pytest.LogCaptureFixture) -> None:
        """A failure to stop the scan is logged, not raised."""
        FakeScanner.stop_error = BleakError("stop")
        await discovered(transport())
        assert "stopping the scan failed" in caplog.text


class TestConnect:
    """Opening links through bleak."""

    async def test_opens_a_link_and_carries_bytes(self) -> None:
        """The link writes without response, delivers notifications, and closes once."""
        subject = transport()
        link = await subject.connect(await discovered(subject))
        client = FakeClient.instances[-1]
        assert client.winrt == {"use_cached_services": False}
        assert set(client.filter) == {service.service for service in SERVICES}
        await link.write(b"\x01")
        assert client.writes == [(b"\x01", False)]
        assert client.notify is not None
        client.notify(None, bytearray(b"\xef\xdd"))
        incoming = link.incoming()
        assert await anext(incoming) == b"\xef\xdd"
        await link.close()
        await link.close()
        assert [data async for data in incoming] == []
        assert client.disconnect_count == 1
        with pytest.raises(AcaiaError) as raised:
            await link.write(b"\x01")
        assert raised.value.kind is AcaiaErrorKind.NOT_CONNECTED

    async def test_writes_with_response_when_required(self) -> None:
        """A characteristic without write-without-response gets writes with response."""
        FakeClient.offered = [FakeService(SERVICES[0], ["notify", "write"])]
        subject = transport()
        link = await subject.connect(await discovered(subject))
        await link.write(b"\x02")
        assert FakeClient.instances[-1].writes == [(b"\x02", True)]
        await link.close()

    async def test_unknown_scale(self) -> None:
        """A scale the scan did not report is not found."""
        with pytest.raises(AcaiaError) as raised:
            await transport().connect("AA:99")
        assert raised.value.kind is AcaiaErrorKind.SCALE_NOT_FOUND

    async def test_second_link_to_the_same_scale_fails(self) -> None:
        """One link per scale; after it closes, a new one can open."""
        subject = transport()
        scale_id = await discovered(subject)
        link = await subject.connect(scale_id)
        with pytest.raises(AcaiaError) as raised:
            await subject.connect(scale_id)
        assert raised.value.kind is AcaiaErrorKind.CONNECTION_FAILED
        await link.close()
        await (await subject.connect(scale_id)).close()

    async def test_retries_a_failed_connection(self) -> None:
        """A first attempt that fails is followed by a second one."""
        FakeClient.connect_errors = [BleakDBusError("org.bluez.Error.Failed", ["abort"])]
        subject = transport()
        link = await subject.connect(await discovered(subject))
        assert len(FakeClient.instances) == 2
        assert FakeClient.instances[0].disconnect_count == 1
        await link.close()

    @pytest.mark.parametrize(
        "offered",
        [
            [],
            [FakeService(SERVICES[2], ["notify"], complete=False)],
        ],
    )
    async def test_service_not_found(self, offered: list[FakeService]) -> None:
        """A device without a service of the protocol is refused and disconnected."""
        FakeClient.offered = offered
        subject = transport()
        with pytest.raises(AcaiaError) as raised:
            await subject.connect(await discovered(subject))
        assert raised.value.kind is AcaiaErrorKind.SERVICE_NOT_FOUND
        assert FakeClient.instances[-1].disconnect_count == 1

    async def test_disconnection_by_the_scale_ends_incoming(self) -> None:
        """When the scale disconnects, incoming ends and writes fail."""
        subject = transport()
        link = await subject.connect(await discovered(subject))
        client = FakeClient.instances[-1]
        client.disconnected_callback(client)
        assert [data async for data in link.incoming()] == []
        with pytest.raises(AcaiaError):
            await link.write(b"\x01")

    async def test_failed_write_and_disconnect(self, caplog: pytest.LogCaptureFixture) -> None:
        """A failed write is a lost connection; a failed disconnect is logged."""
        subject = transport()
        link = await subject.connect(await discovered(subject))
        client = FakeClient.instances[-1]
        client.write_error = BleakError("gone")
        with pytest.raises(AcaiaError) as raised:
            await link.write(b"\x01")
        assert raised.value.kind is AcaiaErrorKind.CONNECTION_LOST
        client.disconnect_error = OSError("gone")
        await link.close()
        assert "disconnecting from" in caplog.text


class TestErrorMapping:
    """Errors of bleak and of the platforms become AcaiaError."""

    @pytest.mark.parametrize(
        ("reason", "issue"),
        [
            (BleakBluetoothNotAvailableReason.NO_BLUETOOTH, BluetoothIssue.UNSUPPORTED),
            (BleakBluetoothNotAvailableReason.NO_BLE_CENTRAL_ROLE, BluetoothIssue.UNSUPPORTED),
            (BleakBluetoothNotAvailableReason.POWERED_OFF, BluetoothIssue.POWERED_OFF),
            (BleakBluetoothNotAvailableReason.DENIED_BY_USER, BluetoothIssue.UNAUTHORIZED),
            (BleakBluetoothNotAvailableReason.DENIED_BY_SYSTEM, BluetoothIssue.UNAUTHORIZED),
            (BleakBluetoothNotAvailableReason.DENIED_BY_UNKNOWN, BluetoothIssue.UNAUTHORIZED),
        ],
    )
    def test_bluetooth_not_available(
        self, reason: BleakBluetoothNotAvailableReason, issue: BluetoothIssue
    ) -> None:
        """Each reason of bleak has an issue."""
        error = acaia_error(BleakBluetoothNotAvailableError("x", reason), Operation.CONNECT)
        assert error.issue is issue

    @pytest.mark.parametrize(
        ("dbus_error", "issue"),
        [
            ("org.bluez.Error.NotReady", BluetoothIssue.POWERED_OFF),
            ("org.bluez.Error.NotAuthorized", BluetoothIssue.UNAUTHORIZED),
            ("org.freedesktop.DBus.Error.ServiceUnknown", BluetoothIssue.UNSUPPORTED),
        ],
    )
    def test_bluez_errors(self, dbus_error: str, issue: BluetoothIssue) -> None:
        """BlueZ errors that say Bluetooth cannot be used."""
        assert acaia_error(BleakDBusError(dbus_error, []), Operation.SCAN).issue is issue

    @pytest.mark.parametrize(
        ("error", "operation", "kind"),
        [
            (BleakDeviceNotFoundError("AA"), Operation.CONNECT, AcaiaErrorKind.SCALE_NOT_FOUND),
            (TimeoutError(), Operation.CONNECT, AcaiaErrorKind.CONNECTION_TIMED_OUT),
            (asyncio.TimeoutError(), Operation.CONNECT, AcaiaErrorKind.CONNECTION_TIMED_OUT),
            (
                BleakDBusError("org.bluez.Error.Failed", []),
                Operation.CONNECT,
                AcaiaErrorKind.CONNECTION_FAILED,
            ),
            (OSError(-2147023673, "WinRT"), Operation.CONNECT, AcaiaErrorKind.CONNECTION_FAILED),
            (BleakError("x"), Operation.WRITE, AcaiaErrorKind.CONNECTION_LOST),
            (FileNotFoundError(), Operation.SCAN, AcaiaErrorKind.BLUETOOTH_UNAVAILABLE),
            (ConnectionRefusedError(), Operation.SCAN, AcaiaErrorKind.BLUETOOTH_UNAVAILABLE),
            (PermissionError(), Operation.SCAN, AcaiaErrorKind.BLUETOOTH_UNAVAILABLE),
        ],
    )
    def test_kinds(self, error: BaseException, operation: Operation, kind: AcaiaErrorKind) -> None:
        """Other errors map to a kind by what the SDK was doing."""
        assert acaia_error(error, operation).kind is kind

    @pytest.mark.parametrize(
        "error",
        [
            BleakDBusError("org.bluez.Error.InProgress", ["Operation already in progress"]),
            BleakDBusError("org.bluez.Error.Failed", ["abort"]),
            BleakBluetoothNotAvailableError("resetting", BleakBluetoothNotAvailableReason.UNKNOWN),
            BleakError("x"),
            OSError(-2147023673, "WinRT"),
        ],
    )
    def test_passing_scan_errors_are_not_unsupported(
        self, error: BaseException, caplog: pytest.LogCaptureFixture
    ) -> None:
        """An unrecognised scan error is a failure that may pass, not missing hardware."""
        with caplog.at_level(logging.WARNING, logger="acaia_sdk.bluetooth"):
            mapped = acaia_error(error, Operation.SCAN)
        assert mapped.kind is AcaiaErrorKind.CONNECTION_FAILED
        assert mapped.issue is None
        assert [record.levelno for record in caplog.records] == [logging.WARNING]
        assert repr(error) in caplog.text

    def test_acaia_error_is_unchanged(self) -> None:
        """An AcaiaError passes through."""
        error = AcaiaError(AcaiaErrorKind.SERVICE_NOT_FOUND)
        assert acaia_error(error, Operation.CONNECT) is error
