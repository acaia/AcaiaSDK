"""Frames and message types. See section 3 of the Acaia Open Protocol."""

from __future__ import annotations

from dataclasses import dataclass
from enum import IntEnum

from acaia_sdk._protocol.checksum import CHECKSUM_LENGTH, checksum


class MessageType(IntEnum):
    """The message types of the Acaia Open Protocol."""

    HEARTBEAT = 0x00
    """Heartbeat command, application to scale."""

    TARE = 0x04
    """Tare command, application to scale."""

    STATUS_REQUEST = 0x06
    """Status request command, application to scale."""

    STATUS = 0x08
    """Status message, scale to application."""

    IDENTIFY = 0x0B
    """Identify command, application to scale."""

    EVENT = 0x0C
    """Notification request (application to scale) and event message (scale to application)."""

    TIMER = 0x0D
    """Timer command (application to scale) and timer message (scale to application)."""


#: The message types an application receives whose payload begins with a length byte.
LENGTH_PREFIXED_TYPES = frozenset({MessageType.STATUS, MessageType.EVENT})

#: The message types an application receives whose payload has a fixed length, with that length.
FIXED_PAYLOAD_LENGTHS: dict[int, int] = {MessageType.TIMER: 2}

#: The two bytes that begin every frame.
HEADER = bytes((0xEF, 0xDD))

#: The number of bytes before the payload: the header and the message type.
PREFIX_LENGTH = len(HEADER) + 1

#: The number of bytes in a frame besides the payload: header, message type, and checksum.
OVERHEAD = PREFIX_LENGTH + CHECKSUM_LENGTH


@dataclass(frozen=True)
class Frame:
    """One protocol frame: header, message type, payload, and checksum."""

    type: int
    """The message type byte."""

    payload: bytes
    """The payload bytes, without header, message type, or checksum."""

    @property
    def data(self) -> bytes:
        """The complete frame as it is written to, or read from, the scale."""
        return HEADER + bytes((self.type,)) + self.payload + checksum(self.payload)
