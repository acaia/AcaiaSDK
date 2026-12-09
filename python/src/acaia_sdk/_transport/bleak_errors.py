"""Maps the errors of bleak and of the platform Bluetooth stacks to ``AcaiaError``.

Bleak reports most problems with its own exceptions. BlueZ errors arrive as D-Bus errors, and
the Windows Runtime and the D-Bus socket raise ``OSError``. Core Bluetooth problems arrive as
``BleakBluetoothNotAvailableError`` or ``BleakError``.
"""

from __future__ import annotations

import asyncio
import logging
from enum import Enum

from bleak.exc import (
    BleakBluetoothNotAvailableError,
    BleakBluetoothNotAvailableReason,
    BleakDBusError,
    BleakDeviceNotFoundError,
    BleakError,
)

from acaia_sdk.errors import AcaiaError, AcaiaErrorKind, BluetoothIssue

_log = logging.getLogger("acaia_sdk.bluetooth")


class Operation(Enum):
    """What the SDK was doing when an error occurred. It decides the kind of an unknown error."""

    SCAN = "scan"
    """Scanning. An unknown error, often a passing one such as a scan already in progress in
    BlueZ, is reported as a failed connection, as the C# SDK does on Linux. Only the errors that
    really mean there is no Bluetooth are reported as ``UNSUPPORTED``."""

    CONNECT = "connect"
    """Opening a link. An unknown error means that the connection failed."""

    WRITE = "write"
    """Writing to an open link. An unknown error means that the connection was lost."""


#: The Bluetooth issue for each reason bleak gives. ``UNKNOWN``, which Core Bluetooth reports
#: while its service resets, is missing on purpose: it passes, so it is not an issue.
_REASON_ISSUES: dict[BleakBluetoothNotAvailableReason, BluetoothIssue] = {
    BleakBluetoothNotAvailableReason.NO_BLUETOOTH: BluetoothIssue.UNSUPPORTED,
    BleakBluetoothNotAvailableReason.NO_BLE_CENTRAL_ROLE: BluetoothIssue.UNSUPPORTED,
    BleakBluetoothNotAvailableReason.POWERED_OFF: BluetoothIssue.POWERED_OFF,
    BleakBluetoothNotAvailableReason.DENIED_BY_USER: BluetoothIssue.UNAUTHORIZED,
    BleakBluetoothNotAvailableReason.DENIED_BY_SYSTEM: BluetoothIssue.UNAUTHORIZED,
    BleakBluetoothNotAvailableReason.DENIED_BY_UNKNOWN: BluetoothIssue.UNAUTHORIZED,
}

#: The Bluetooth issue for the D-Bus errors of BlueZ that say Bluetooth cannot be used.
_DBUS_ISSUES: dict[str, BluetoothIssue] = {
    "org.bluez.Error.NotReady": BluetoothIssue.POWERED_OFF,
    "org.bluez.Error.NotAuthorized": BluetoothIssue.UNAUTHORIZED,
    "org.freedesktop.DBus.Error.AccessDenied": BluetoothIssue.UNAUTHORIZED,
    "org.freedesktop.DBus.Error.ServiceUnknown": BluetoothIssue.UNSUPPORTED,
}

#: The errors that mean an operation took too long. They differ before Python 3.11.
_TIMEOUT_ERRORS = (TimeoutError, asyncio.TimeoutError)

#: The kind of an error that is not recognised, by operation.
_FALLBACK_KINDS: dict[Operation, AcaiaErrorKind] = {
    Operation.SCAN: AcaiaErrorKind.CONNECTION_FAILED,
    Operation.CONNECT: AcaiaErrorKind.CONNECTION_FAILED,
    Operation.WRITE: AcaiaErrorKind.CONNECTION_LOST,
}


def acaia_error(error: BaseException, operation: Operation) -> AcaiaError:
    """Convert an error of bleak or of the platform to an ``AcaiaError``.

    Args:
        error: The error raised while scanning, connecting, or writing.
        operation: What the SDK was doing.

    Returns:
        The error to raise. An ``AcaiaError`` is returned unchanged.
    """
    if isinstance(error, AcaiaError):
        return error
    issue = _bluetooth_issue(error)
    if issue is not None:
        return AcaiaError.bluetooth_unavailable(issue)
    if isinstance(error, BleakDeviceNotFoundError):
        return AcaiaError(AcaiaErrorKind.SCALE_NOT_FOUND)
    if isinstance(error, _TIMEOUT_ERRORS) and operation is Operation.CONNECT:
        return AcaiaError(AcaiaErrorKind.CONNECTION_TIMED_OUT)
    kind = _FALLBACK_KINDS[operation]
    _log.warning(
        "unrecognised error during %s, reported as %s: %r", operation.value, kind.value, error
    )
    return AcaiaError(kind)


def _bluetooth_issue(error: BaseException) -> BluetoothIssue | None:
    """The Bluetooth issue an error reports, or ``None`` when it reports none."""
    if isinstance(error, BleakBluetoothNotAvailableError):
        return _REASON_ISSUES.get(error.reason)
    if isinstance(error, BleakDBusError):
        return _DBUS_ISSUES.get(error.dbus_error)
    if isinstance(error, (FileNotFoundError, ConnectionRefusedError)):
        # The D-Bus system socket is missing or refused: BlueZ is not running.
        return BluetoothIssue.UNSUPPORTED
    if isinstance(error, PermissionError):
        return BluetoothIssue.UNAUTHORIZED
    return None


#: The errors the platform Bluetooth stacks raise from an operation on a device.
BLUETOOTH_ERRORS: tuple[type[Exception], ...] = (BleakError, OSError, *_TIMEOUT_ERRORS)
