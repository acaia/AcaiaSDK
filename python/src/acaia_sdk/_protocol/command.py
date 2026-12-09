"""The commands an application sends. See section 5 of the Acaia Open Protocol.

These are the only messages the SDK sends.
"""

from __future__ import annotations

import math
from dataclasses import dataclass
from enum import IntEnum

from acaia_sdk._protocol.frame import Frame, MessageType
from acaia_sdk.models import EventIntervals

#: The identification string every application sends.
_IDENTITY = b"012345678901234"

#: The constant payload of the heartbeat.
_HEARTBEAT_PAYLOAD = bytes((0x02, 0x00))

#: The payload of the tare and status request commands.
_ZERO_PAYLOAD = bytes((0x00,))

#: The unit of the weight and timer intervals, in seconds.
_TENTH_OF_SECOND = 0.1

#: The unit of the battery interval, in seconds.
_TEN_SECONDS = 10.0

#: The largest value of one byte.
_BYTE_MAX = 0xFF

#: The value the timer counter returns to after the largest one.
COUNTER_MODULUS = 256


class TimerAction(IntEnum):
    """What a timer command asks the scale to do."""

    START = 0x00
    """Start counting."""

    RESET = 0x01
    """Return to zero and to the ready state."""

    STOP = 0x02
    """Stop counting and keep the value."""


@dataclass(frozen=True)
class Heartbeat:
    """Tells the scale the application is still connected. Sent every 2 seconds."""

    @property
    def frame(self) -> Frame:
        """The frame to write to the scale."""
        return Frame(MessageType.HEARTBEAT, _HEARTBEAT_PAYLOAD)


@dataclass(frozen=True)
class Identify:
    """Identifies the application to the scale."""

    @property
    def frame(self) -> Frame:
        """The frame to write to the scale."""
        return Frame(MessageType.IDENTIFY, _IDENTITY)


@dataclass(frozen=True)
class Tare:
    """Sets the current weight as zero."""

    @property
    def frame(self) -> Frame:
        """The frame to write to the scale."""
        return Frame(MessageType.TARE, _ZERO_PAYLOAD)


@dataclass(frozen=True)
class StatusRequest:
    """Asks the scale to send a status message."""

    @property
    def frame(self) -> Frame:
        """The frame to write to the scale."""
        return Frame(MessageType.STATUS_REQUEST, _ZERO_PAYLOAD)


@dataclass(frozen=True)
class NotificationRequest:
    """Asks the scale to send event messages at the given intervals.

    The weight and the timer intervals are in tenths of a second, the battery interval in tens
    of seconds, each from 1 to 255.
    """

    weight: int
    """The weight interval byte."""

    battery: int
    """The battery interval byte."""

    timer: int
    """The timer interval byte."""

    @classmethod
    def of(cls, intervals: EventIntervals) -> NotificationRequest:
        """Build the request for intervals in seconds.

        Args:
            intervals: The intervals. Each one is rounded to its unit and kept between 1 and 255.

        Returns:
            The command.
        """
        return cls(
            weight=interval_byte(intervals.weight, _TENTH_OF_SECOND),
            battery=interval_byte(intervals.battery, _TEN_SECONDS),
            timer=interval_byte(intervals.timer, _TENTH_OF_SECOND),
        )

    @property
    def frame(self) -> Frame:
        """The frame to write to the scale."""
        payload = bytes((0x09, 0x00, self.weight, 0x01, self.battery, 0x02, self.timer, 0x03, 0x04))
        return Frame(MessageType.EVENT, payload)


@dataclass(frozen=True)
class TimerCommand:
    """Starts, stops, or resets the timer."""

    action: TimerAction
    """What the timer is to do."""

    counter: int = 0
    """The first payload byte, which goes up by one with every timer command of a connection."""

    @property
    def frame(self) -> Frame:
        """The frame to write to the scale."""
        return Frame(MessageType.TIMER, bytes((self.counter, self.action)))


#: A command an application sends to a scale.
Command = Heartbeat | Identify | Tare | StatusRequest | NotificationRequest | TimerCommand


def interval_byte(seconds: float, unit: float) -> int:
    """Convert an interval in seconds to a number of units.

    Args:
        seconds: The interval. It is rounded to a whole number of units.
        unit: The length of one unit in seconds.

    Returns:
        The units, kept between 1 and 255. A value that is not a number gives 1.
    """
    units = seconds / unit
    if math.isnan(units) or units < 1:
        return 1
    if units >= _BYTE_MAX:
        return _BYTE_MAX
    # Round half away from zero, as the other SDKs do.
    return max(1, math.floor(units + 0.5))
