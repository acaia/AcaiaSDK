"""The Acaia SDK for Python: weight, tare, timer, and battery of Acaia scales over Bluetooth LE.

```python
import asyncio
from contextlib import aclosing

from acaia_sdk import AcaiaCentral


async def main() -> None:
    central = AcaiaCentral()
    async with aclosing(central.scan()) as scan:
        found = await anext(scan)
    async with await central.connect(found) as scale:
        await scale.tare()
        async for weight in scale.weight_updates():
            print(weight.value, weight.unit, weight.is_stable)


asyncio.run(main())
```

The SDK logs through the ``logging`` module, under the logger ``acaia_sdk``.
"""

from __future__ import annotations

import logging

from acaia_sdk._support.broadcaster import UpdateStream
from acaia_sdk.central import AcaiaCentral
from acaia_sdk.errors import AcaiaError, AcaiaErrorKind, BluetoothIssue
from acaia_sdk.models import (
    ConnectionState,
    DisconnectReason,
    DiscoveredScale,
    EventIntervals,
    PacketDirection,
    RawPacket,
    ScaleStatus,
    ScaleTimer,
    TimerState,
    Weight,
    WeightUnit,
)
from acaia_sdk.scale import AcaiaScale

__all__ = [
    "AcaiaCentral",
    "AcaiaError",
    "AcaiaErrorKind",
    "AcaiaScale",
    "BluetoothIssue",
    "ConnectionState",
    "DisconnectReason",
    "DiscoveredScale",
    "EventIntervals",
    "PacketDirection",
    "RawPacket",
    "ScaleStatus",
    "ScaleTimer",
    "TimerState",
    "UpdateStream",
    "Weight",
    "WeightUnit",
]

__version__ = "1.0.0"

# A library adds no handler of its own: the application decides where the messages go.
logging.getLogger(__name__).addHandler(logging.NullHandler())
