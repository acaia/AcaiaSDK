"""Finds frames in the stream of bytes a scale sends. See section 3.2 of the Acaia Open Protocol."""

from __future__ import annotations

from dataclasses import dataclass
from enum import Enum

from acaia_sdk._protocol.checksum import CHECKSUM_LENGTH, checksum
from acaia_sdk._protocol.frame import (
    FIXED_PAYLOAD_LENGTHS,
    HEADER,
    LENGTH_PREFIXED_TYPES,
    OVERHEAD,
    PREFIX_LENGTH,
    Frame,
)


class FrameFailure(Enum):
    """Why a candidate frame was rejected."""

    CHECKSUM_MISMATCH = "checksum"
    """The checksum bytes do not match the payload."""

    INVALID_LENGTH = "length"
    """The length byte is zero."""


#: One thing the assembler reports: a valid frame, or a rejected one.
AssemblerOutput = Frame | FrameFailure


@dataclass(frozen=True)
class _Wait:
    """More bytes are needed. The bytes must be kept."""

    kept: bytes
    """The bytes to keep for the next input."""


@dataclass(frozen=True)
class _Advance:
    """Examination continues from the remaining bytes, after reporting the output, if any."""

    rest: bytes
    """The bytes still to examine."""

    output: AssemblerOutput | None
    """What to report, or ``None``."""


@dataclass(frozen=True)
class FrameAssembler:
    """Finds frames in the stream of bytes a scale sends.

    A frame can span several notifications, and one notification can hold several frames, so the
    assembler keeps the bytes that do not yet form a complete frame. It is a value: ``feed``
    returns a new assembler and leaves the original unchanged.
    """

    buffer: bytes = b""
    """Bytes received so far that do not yet form a complete frame."""

    def feed(self, data: bytes) -> tuple[FrameAssembler, list[AssemblerOutput]]:
        """Add received bytes and report every frame they complete.

        Args:
            data: The value of one notification, or any other piece of the byte stream.

        Returns:
            The assembler to use for the next bytes, and the frames and failures found, in order.
        """
        remaining = self.buffer + data
        outputs: list[AssemblerOutput] = []
        while True:
            step = _step(remaining)
            if isinstance(step, _Wait):
                return FrameAssembler(step.kept), outputs
            remaining = step.rest
            if step.output is not None:
                outputs.append(step.output)


def _step(data: bytes) -> _Wait | _Advance:
    """Examine the buffered bytes once, following the steps of section 3.2."""
    start = data.find(HEADER)
    if start < 0:
        # Keep a final header byte: the second one can arrive in the next notification.
        return _Wait(data[-1:] if data.endswith(HEADER[:1]) else b"")
    candidate = data[start:]
    after_header = candidate[len(HEADER) :]
    if not after_header:
        return _Wait(candidate)
    message_type = after_header[0]
    length = FIXED_PAYLOAD_LENGTHS.get(message_type)
    if length is None:
        if message_type not in LENGTH_PREFIXED_TYPES:
            return _Advance(after_header, None)
        if len(after_header) < 2:
            return _Wait(candidate)
        length = after_header[1]
        if length == 0:
            return _Advance(after_header, FrameFailure.INVALID_LENGTH)
    return _complete(candidate, after_header, message_type, length)


def _complete(
    candidate: bytes, after_header: bytes, message_type: int, length: int
) -> _Wait | _Advance:
    """Check the whole frame once its payload length is known."""
    total = OVERHEAD + length
    if len(candidate) < total:
        return _Wait(candidate)
    payload = candidate[PREFIX_LENGTH : PREFIX_LENGTH + length]
    received = candidate[PREFIX_LENGTH + length : PREFIX_LENGTH + length + CHECKSUM_LENGTH]
    if checksum(payload) != received:
        return _Advance(after_header, FrameFailure.CHECKSUM_MISMATCH)
    return _Advance(candidate[total:], Frame(message_type, payload))
