"""The checksum of a frame payload, as defined in section 3 of the Acaia Open Protocol."""

from __future__ import annotations

from collections.abc import Iterable

#: The number of checksum bytes at the end of a frame.
CHECKSUM_LENGTH = 2

#: The modulus of each checksum byte.
_BYTE_MODULUS = 256


def checksum(payload: Iterable[int]) -> bytes:
    """Compute the two checksum bytes of a payload.

    The checksum covers the payload only, not the frame header or the message type. The first
    byte is the sum of the bytes at even indices, the second the sum of the bytes at odd indices,
    each modulo 256.

    Args:
        payload: The payload bytes of a frame. An empty payload has the checksum ``00 00``.

    Returns:
        The two checksum bytes in the order they appear in a frame.
    """
    even = 0
    odd = 0
    for index, byte in enumerate(payload):
        if index % 2 == 0:
            even = (even + byte) % _BYTE_MODULUS
        else:
            odd = (odd + byte) % _BYTE_MODULUS
    return bytes((even, odd))
