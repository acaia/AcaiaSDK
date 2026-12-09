"""Decodes status messages (message type ``08``). See section 6.5 of the Acaia Open Protocol.

The battery level is read on every model. The unit is read at the position section 7 gives for
the model. Every other byte of the message is reserved.
"""

from __future__ import annotations

from dataclasses import dataclass

from acaia_sdk.models import WeightUnit

#: The index of the byte that holds the battery level.
_BATTERY_INDEX = 1

#: The bits of the battery byte that hold the level. Bit 7 is reserved.
_BATTERY_MASK = 0x7F

#: The bits of the unit byte that hold the unit. Bit 7 is reserved.
_UNIT_MASK = 0x7F

#: The unit values that mean ounces. Every other value means grams.
_OUNCE_VALUES = frozenset({1, 5})


@dataclass(frozen=True)
class StatusReading:
    """What a status message reports."""

    battery_percent: int
    """The battery level as a percentage."""

    unit: WeightUnit | None
    """The unit, or ``None`` when the model does not report it or the payload is too short."""


def battery_percent(payload: bytes) -> int | None:
    """Read the battery level from a status message.

    Args:
        payload: The payload of the message, beginning with its length byte.

    Returns:
        The battery level as a percentage, or ``None`` if the payload is too short to contain it.
    """
    if len(payload) <= _BATTERY_INDEX:
        return None
    return payload[_BATTERY_INDEX] & _BATTERY_MASK


def unit(payload: bytes, index: int) -> WeightUnit | None:
    """Read the unit from a status message.

    Args:
        payload: The payload of the message, beginning with its length byte.
        index: The index of the unit byte for the model in use.

    Returns:
        The unit, or ``None`` if the payload is too short to contain it.
    """
    if len(payload) <= index:
        return None
    return WeightUnit.OUNCES if payload[index] & _UNIT_MASK in _OUNCE_VALUES else WeightUnit.GRAMS


def status_reading(payload: bytes, unit_index: int | None) -> StatusReading | None:
    """Read everything this SDK uses from a status message.

    Args:
        payload: The payload of the message, beginning with its length byte.
        unit_index: The index of the unit byte for the model in use, or ``None`` when the model
            does not report the unit.

    Returns:
        The reading, or ``None`` if the payload is too short to contain the battery level.
    """
    battery = battery_percent(payload)
    if battery is None:
        return None
    status_unit = unit(payload, unit_index) if unit_index is not None else None
    return StatusReading(battery_percent=battery, unit=status_unit)


def status_payload(battery: int) -> bytes:
    """Encode the shortest status payload that carries a battery level.

    The SDK never sends this payload to a scale. The simulated scale uses it to produce the
    messages a real scale sends.

    Args:
        battery: The battery level. Only bits 0 to 6 are kept.

    Returns:
        The length byte followed by the battery byte.
    """
    return bytes((_BATTERY_INDEX + 1, battery & _BATTERY_MASK))
