"""The errors the SDK reports."""

from __future__ import annotations

from enum import Enum


class BluetoothIssue(Enum):
    """Why Bluetooth cannot be used."""

    POWERED_OFF = "powered_off"
    """Bluetooth is switched off."""

    UNAUTHORIZED = "unauthorized"
    """The application is not allowed to use Bluetooth."""

    UNSUPPORTED = "unsupported"
    """The device does not support Bluetooth Low Energy, or has no Bluetooth adapter."""


class AcaiaErrorKind(Enum):
    """The kinds of error the SDK reports."""

    BLUETOOTH_UNAVAILABLE = "bluetooth_unavailable"
    """Bluetooth cannot be used. ``AcaiaError.issue`` says why."""

    SCALE_NOT_FOUND = "scale_not_found"
    """The scale is not known. Connect to a scale that the current scan reported."""

    CONNECTION_FAILED = "connection_failed"
    """The connection could not be established."""

    CONNECTION_TIMED_OUT = "connection_timed_out"
    """The scale did not accept the connection in time."""

    SERVICE_NOT_FOUND = "service_not_found"
    """The device does not offer the service this SDK uses."""

    CONNECTION_LOST = "connection_lost"
    """The link dropped, or the scale stopped sending data."""

    NOT_CONNECTED = "not_connected"
    """The scale is no longer connected."""


#: A short description of each kind of error, in English.
_MESSAGES: dict[AcaiaErrorKind, str] = {
    AcaiaErrorKind.SCALE_NOT_FOUND: "The scale was not found. Scan again.",
    AcaiaErrorKind.CONNECTION_FAILED: "The connection could not be established.",
    AcaiaErrorKind.CONNECTION_TIMED_OUT: "The scale did not respond in time.",
    AcaiaErrorKind.SERVICE_NOT_FOUND: "The device is not a supported scale.",
    AcaiaErrorKind.CONNECTION_LOST: "The connection to the scale was lost.",
    AcaiaErrorKind.NOT_CONNECTED: "The scale is not connected.",
}

#: A short description of each Bluetooth issue, in English.
_ISSUE_MESSAGES: dict[BluetoothIssue, str] = {
    BluetoothIssue.POWERED_OFF: "Bluetooth is switched off.",
    BluetoothIssue.UNAUTHORIZED: "This app is not allowed to use Bluetooth.",
    BluetoothIssue.UNSUPPORTED: "This device does not support Bluetooth Low Energy.",
}


class AcaiaError(Exception):
    """An error reported by the SDK. Its message is a short description in English."""

    kind: AcaiaErrorKind
    """The kind of error."""

    issue: BluetoothIssue | None
    """Why Bluetooth cannot be used, when ``kind`` is ``BLUETOOTH_UNAVAILABLE``."""

    def __init__(self, kind: AcaiaErrorKind, issue: BluetoothIssue | None = None) -> None:
        """Create an error.

        Args:
            kind: The kind of error.
            issue: Why Bluetooth cannot be used. Required for ``BLUETOOTH_UNAVAILABLE``, and
                not allowed for the other kinds.

        Raises:
            ValueError: When ``issue`` does not fit ``kind``.
        """
        if (kind is AcaiaErrorKind.BLUETOOTH_UNAVAILABLE) != (issue is not None):
            raise ValueError("A Bluetooth issue goes with BLUETOOTH_UNAVAILABLE, and only with it.")
        message = _ISSUE_MESSAGES[issue] if issue is not None else _MESSAGES[kind]
        super().__init__(message)
        self.kind = kind
        self.issue = issue

    @classmethod
    def bluetooth_unavailable(cls, issue: BluetoothIssue) -> AcaiaError:
        """Create an error that says that Bluetooth cannot be used.

        Args:
            issue: Why Bluetooth cannot be used.

        Returns:
            The error.
        """
        return cls(AcaiaErrorKind.BLUETOOTH_UNAVAILABLE, issue)

    def __repr__(self) -> str:
        """Show the kind and, for a Bluetooth error, the issue."""
        issue = f", {self.issue.name}" if self.issue is not None else ""
        return f"AcaiaError({self.kind.name}{issue})"
