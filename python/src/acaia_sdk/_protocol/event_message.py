"""Decodes event messages (message type ``0C``). See section 6.1 to 6.4 of the protocol."""

from __future__ import annotations

from dataclasses import dataclass, replace
from decimal import Decimal
from enum import IntEnum

from acaia_sdk.models import TimerState, WeightUnit

#: The largest number of decimal places a valid weight item can have.
MAX_DECIMAL_PLACES = 5

#: The number of decimal places from which a reading is in ounces.
_OUNCES_DECIMAL_PLACES = 3

#: The decimal places of a weight in grams on Cinco and Pyxis (section 6.7).
_STATUS_GRAMS_DECIMAL_PLACES = 2

#: The decimal places of a weight in ounces on Cinco and Pyxis (section 6.7).
_STATUS_OUNCES_DECIMAL_PLACES = 4

#: The length of the weight item data.
_WEIGHT_LENGTH = 6

#: The flag bit that is set while the weight is still changing.
_CHANGING_FLAG = 0x01

#: The flag bit that is set when the weight is negative.
_NEGATIVE_FLAG = 0x02

#: The state byte values of the timer item.
_TIMER_STATES: dict[int, TimerState] = {
    0x00: TimerState.READY,
    0x01: TimerState.RUNNING,
    0x02: TimerState.STOPPED,
}

#: The byte of each timer state, for encoding.
_TIMER_STATE_BYTES: dict[TimerState, int] = {state: byte for byte, state in _TIMER_STATES.items()}

#: The largest value of one byte.
_BYTE_MAX = 0xFF


class _ItemId(IntEnum):
    """The item ids this SDK understands."""

    WEIGHT = 0x05
    BATTERY = 0x06
    TIMER = 0x07
    KEY = 0x08
    ACKNOWLEDGEMENT = 0x0B


#: The values of the item ids this SDK understands.
_ITEM_IDS = frozenset(int(item_id) for item_id in _ItemId)


@dataclass(frozen=True)
class WeightReading:
    """A weight item from an event message. See section 6.2 of the Acaia Open Protocol."""

    raw_value: int
    """The unsigned integer value the scale sent."""

    decimal_places: int
    """The number of decimal places in ``raw_value``."""

    is_stable: bool
    """Whether the weight has settled."""

    is_negative: bool
    """Whether the weight is below zero."""

    @property
    def unit(self) -> WeightUnit:
        """The unit, which the scale indicates through the number of decimal places."""
        return (
            WeightUnit.OUNCES if self.decimal_places >= _OUNCES_DECIMAL_PLACES else WeightUnit.GRAMS
        )

    @property
    def value(self) -> Decimal:
        """The signed weight in ``unit``. A zero weight is never negative."""
        magnitude = Decimal(self.raw_value).scaleb(-self.decimal_places)
        return -magnitude if self.is_negative and self.raw_value != 0 else magnitude

    def with_decimal_places_for(self, status_unit: WeightUnit) -> WeightReading:
        """Return this reading with the decimal places that Cinco and Pyxis use for a unit.

        These two models send a wrong number of decimal places in the weight item. The unit in
        their status message gives the right one. See section 6.7 of the Acaia Open Protocol.

        Args:
            status_unit: The unit from the last status message.

        Returns:
            The corrected reading.
        """
        places = (
            _STATUS_OUNCES_DECIMAL_PLACES
            if status_unit is WeightUnit.OUNCES
            else _STATUS_GRAMS_DECIMAL_PLACES
        )
        return replace(self, decimal_places=places)


@dataclass(frozen=True)
class TimerReading:
    """A timer item from an event message. See section 6.3 of the Acaia Open Protocol."""

    minutes: int
    """Whole minutes elapsed."""

    seconds: int
    """Seconds elapsed within the current minute."""

    tenths: int
    """Tenths of a second elapsed within the current second."""

    state: TimerState | None
    """The timer state, or ``None`` when the item has no state byte or an unknown one."""

    @property
    def elapsed_tenths(self) -> int:
        """The elapsed time in tenths of a second."""
        return (self.minutes * 60 + self.seconds) * 10 + self.tenths

    def with_state(self, state: TimerState | None) -> TimerReading:
        """Return this reading with another state."""
        return replace(self, state=state)


#: A timer at zero in the ready state.
TIMER_ZERO = TimerReading(minutes=0, seconds=0, tenths=0, state=TimerState.READY)


@dataclass(frozen=True)
class BatteryReading:
    """A battery item from an event message. See section 6.4 of the Acaia Open Protocol."""

    percent: int
    """The battery level as a percentage."""


#: One item of an event message.
EventItem = WeightReading | TimerReading | BatteryReading


def event_items(payload: bytes, timer_length: int) -> list[EventItem]:
    """Read the items of an event message.

    Key and acknowledgement items are passed over, because the items after them can hold a
    weight or a timer value. Reading stops at the first item whose id is not understood, whose
    data is incomplete, or whose content is not valid. The items before it are returned.

    Args:
        payload: The payload of the message, beginning with its length byte.
        timer_length: The length of the timer item for the connected scale model: 3 or 4.

    Returns:
        The items in the order they appear.
    """
    if not payload:
        return []
    remaining = payload[1 : payload[0]]
    items: list[EventItem] = []
    while remaining and remaining[0] in _ITEM_IDS:
        item_id = _ItemId(remaining[0])
        size = _data_length(item_id, timer_length)
        data = remaining[1 : 1 + size]
        if len(data) != size:
            break
        decoded = _decode(item_id, data)
        if decoded is None:
            break
        items.extend(decoded)
        remaining = remaining[1 + size :]
    return items


def _data_length(item_id: _ItemId, timer_length: int) -> int:
    """The data length of an item."""
    lengths = {
        _ItemId.WEIGHT: _WEIGHT_LENGTH,
        _ItemId.BATTERY: 1,
        _ItemId.TIMER: timer_length,
        _ItemId.KEY: 1,
        _ItemId.ACKNOWLEDGEMENT: 2,
    }
    return lengths[item_id]


def _decode(item_id: _ItemId, data: bytes) -> list[EventItem] | None:
    """Decode one item from data of the correct length.

    Returns:
        What the item reports, which is nothing for a key or an acknowledgement item, or
        ``None`` if the content of the item is not valid.
    """
    if item_id is _ItemId.WEIGHT:
        weight = _weight(data)
        return None if weight is None else [weight]
    if item_id is _ItemId.BATTERY:
        return [BatteryReading(data[0])]
    if item_id is _ItemId.TIMER:
        state = _TIMER_STATES.get(data[3]) if len(data) > 3 else None
        return [TimerReading(minutes=data[0], seconds=data[1], tenths=data[2], state=state)]
    return []


def _weight(data: bytes) -> WeightReading | None:
    """Decode the data of a weight item, or return ``None`` if it has too many decimal places."""
    decimal_places = data[4]
    if decimal_places > MAX_DECIMAL_PLACES:
        return None
    flags = data[5]
    return WeightReading(
        raw_value=int.from_bytes(data[0:4], "little"),
        decimal_places=decimal_places,
        is_stable=flags & _CHANGING_FLAG == 0,
        is_negative=flags & _NEGATIVE_FLAG != 0,
    )


def event_payload(items: list[EventItem]) -> bytes:
    """Encode items as the payload of an event message, including the leading length byte.

    The SDK never sends this payload to a scale. The simulated scale uses it to produce the
    messages a real scale sends.

    Args:
        items: The items, in order. Reserved flag bits are written as zero.

    Returns:
        The payload. The length byte saturates at 255.
    """
    body = b"".join(_encode(item) for item in items)
    return bytes((min(len(body) + 1, _BYTE_MAX),)) + body


def _encode(item: EventItem) -> bytes:
    """Encode one item as its id byte followed by its data."""
    if isinstance(item, WeightReading):
        flags = (0 if item.is_stable else _CHANGING_FLAG) | (
            _NEGATIVE_FLAG if item.is_negative else 0
        )
        value = item.raw_value.to_bytes(4, "little")
        return bytes((_ItemId.WEIGHT,)) + value + bytes((item.decimal_places, flags))
    if isinstance(item, BatteryReading):
        return bytes((_ItemId.BATTERY, item.percent))
    state = b"" if item.state is None else bytes((_TIMER_STATE_BYTES[item.state],))
    return bytes((_ItemId.TIMER, item.minutes, item.seconds, item.tenths)) + state
