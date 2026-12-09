"""The values the SDK delivers and accepts."""

from __future__ import annotations

from dataclasses import dataclass, field
from datetime import datetime, timezone
from decimal import Decimal
from enum import Enum

from acaia_sdk._protocol.scale_model import ScaleModel, model_for_name


class WeightUnit(Enum):
    """The unit of a weight reading."""

    GRAMS = "g"
    """Grams."""

    OUNCES = "oz"
    """Ounces."""


class TimerState(Enum):
    """The state of a scale's timer."""

    READY = "ready"
    """The timer is at zero and not counting."""

    RUNNING = "running"
    """The timer is counting."""

    STOPPED = "stopped"
    """The timer is not counting and keeps its value."""


@dataclass(frozen=True)
class Weight:
    """A weight reading from a scale."""

    value: Decimal
    """The weight in ``unit``. Negative when the load is below the tare point."""

    unit: WeightUnit
    """The unit the scale is set to."""

    decimal_places: int
    """The number of digits the scale reports after the decimal point."""

    is_stable: bool
    """``True`` when the weight has settled, ``False`` while it is still changing."""


@dataclass(frozen=True)
class ScaleTimer:
    """The timer of a scale."""

    elapsed: float
    """The elapsed time in seconds, with a resolution of 0.1 s."""

    state: TimerState | None
    """The timer state, or ``None`` when it is not known.

    Onyx reports the state with every reading. Pyxis2 reports it when its timer changes on the
    scale itself, so the state is ``None`` before the first such change and again after each
    timer command of the application. The other models do not report it.
    """


@dataclass(frozen=True)
class ScaleStatus:
    """The status of a scale. A scale sends it from time to time, and after a status request."""

    battery_percent: int
    """The battery level in percent, 0 to 100."""

    unit: WeightUnit | None
    """The unit the scale is set to, or ``None`` when the scale does not report it in its status.

    Onyx does not: read the unit from ``Weight.unit``.
    """


@dataclass(frozen=True)
class DiscoveredScale:
    """A scale found by ``AcaiaCentral.scan()``.

    Creating one with a name that is not the name of a supported model raises ``ValueError``.
    ``AcaiaCentral.connect()`` accepts only scales that a scan reported.
    """

    id: str
    """The identifier of the scale: its Bluetooth address, or on macOS a UUID from the system."""

    name: str
    """The Bluetooth name the scale advertises."""

    rssi: int | None = None
    """The signal strength in dBm when the scale was found, or ``None`` when it is not known."""

    _model: ScaleModel = field(init=False, repr=False, compare=False)
    """The model identified from the name."""

    def __post_init__(self) -> None:
        """Identify the model from the name.

        Raises:
            ValueError: When the name is not the name of a supported model.
        """
        model = model_for_name(self.name)
        if model is None:
            raise ValueError(f"{self.name!r} is not the name of a supported scale.")
        object.__setattr__(self, "_model", model)

    @property
    def has_timer(self) -> bool:
        """Whether the scale has a timer.

        Umbra and Umbra Duo have none. A scale whose name begins with ``ACAIAS`` but not with
        ``ACAIAS-P`` is treated as Umbra.
        """
        return self._model.has_timer


@dataclass(frozen=True)
class EventIntervals:
    """How often a scale reports the weight, the timer, and the battery level.

    See section 5.3 of the Acaia Open Protocol. Not every model follows every interval: the rate
    of the updates shows what the connected scale does. A value outside its range becomes the
    nearest end of the range when it is sent, and a value between two steps is rounded.
    """

    weight: float = 0.1
    """The time between two weight reports in seconds, from 0.1 to 25.5, in steps of 0.1."""

    timer: float = 0.5
    """The time between two timer reports in seconds, from 0.1 to 25.5, in steps of 0.1."""

    battery: float = 20.0
    """The time between two battery reports in seconds, from 10 to 2550, in steps of 10."""


class PacketDirection(Enum):
    """The direction of a raw packet."""

    SENT = "sent"
    """Written by the SDK to the scale."""

    RECEIVED = "received"
    """Notified by the scale."""


def _now() -> datetime:
    """The current time, with its time zone."""
    return datetime.now(timezone.utc)


@dataclass(frozen=True)
class RawPacket:
    """The bytes of one Bluetooth write or one Bluetooth notification, for diagnostics.

    A packet is not always one frame: a frame from the scale can be split over several
    notifications, and one notification can hold more than one frame. Packets from the scale can
    also hold messages that this SDK does not decode. The Acaia Open Protocol describes the ones
    it does.
    """

    direction: PacketDirection
    """The direction of the packet."""

    data: bytes
    """The bytes of the packet."""

    timestamp: datetime = field(default_factory=_now)
    """When the SDK wrote or received the packet."""

    @property
    def hex_string(self) -> str:
        """The bytes in uppercase hexadecimal, separated by spaces: ``EF DD 00 02 00 02 00``."""
        return self.data.hex(" ").upper()


class DisconnectReason(Enum):
    """Why a connection to a scale ended."""

    REQUESTED = "requested"
    """The application disconnected, or cancelled the connection attempt."""

    CONNECTION_LOST = "connection_lost"
    """The link dropped, or the scale stopped sending data."""


@dataclass(frozen=True)
class ConnectionState:
    """The state of the connection to a scale.

    Compare with ``ConnectionState.connected()`` and ``ConnectionState.disconnected(reason)``.
    An ``AcaiaScale`` does not reconnect: after a disconnection, connect again to get a new one.
    """

    is_connected: bool
    """Whether the scale is connected and sending data."""

    reason: DisconnectReason | None = None
    """Why the connection ended, or ``None`` while it is connected."""

    @classmethod
    def connected(cls) -> ConnectionState:
        """The scale is connected and sending data."""
        return cls(is_connected=True)

    @classmethod
    def disconnected(cls, reason: DisconnectReason) -> ConnectionState:
        """The connection ended.

        Args:
            reason: Why the connection ended.

        Returns:
            The state.
        """
        return cls(is_connected=False, reason=reason)
