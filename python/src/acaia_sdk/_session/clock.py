"""Sources of time for a session. Times are integers in milliseconds."""

from __future__ import annotations

import asyncio
import time
from typing import Protocol

#: The number of nanoseconds in one millisecond.
_NANOSECONDS_PER_MILLISECOND = 1_000_000

#: The number of milliseconds in one second.
MILLISECONDS_PER_SECOND = 1_000


class SessionClock(Protocol):
    """A source of monotonic time that can also wait."""

    def now(self) -> int:
        """The current time in milliseconds. Only differences between two values are meaningful."""
        ...

    async def sleep_until(self, deadline: int) -> None:
        """Wait until ``now()`` reaches ``deadline``. Return at once when it already has."""
        ...


class SystemClock:
    """The monotonic clock of the device, with ``asyncio`` sleeps."""

    def now(self) -> int:
        """The time since an arbitrary point, in milliseconds. See ``SessionClock.now``.

        The time comes from the performance counter, which is monotonic. Before Python 3.13,
        ``time.monotonic`` counts in steps of 15.6 ms on Windows, which is too coarse here.
        """
        return time.perf_counter_ns() // _NANOSECONDS_PER_MILLISECOND

    async def sleep_until(self, deadline: int) -> None:
        """Wait until the clock reaches ``deadline``. See ``SessionClock.sleep_until``."""
        # A sleep can end slightly early, so the time is read again after each one.
        while (remaining := deadline - self.now()) > 0:  # noqa: ASYNC110 - waits for a time.
            await asyncio.sleep(remaining / MILLISECONDS_PER_SECOND)
