"""The clock of the device."""

from __future__ import annotations

import asyncio
import time

import pytest

from acaia_sdk._session.clock import SystemClock

#: The number of nanoseconds in one millisecond.
NANOSECONDS_PER_MILLISECOND = 1_000_000

#: The number of nanoseconds in one second.
NANOSECONDS_PER_SECOND = 1_000_000_000


async def test_sleep_until_sleeps_again_after_an_early_wake(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    """A sleep can end early, so the clock sleeps again until it reaches the deadline."""
    now = 0
    sleeps: list[float] = []

    async def early_sleep(seconds: float) -> None:
        """Move the time forward by 0.4 ms less than asked."""
        nonlocal now
        sleeps.append(seconds)
        now += round(seconds * NANOSECONDS_PER_SECOND) - 400_000

    monkeypatch.setattr(time, "perf_counter_ns", lambda: now)
    monkeypatch.setattr(asyncio, "sleep", early_sleep)
    clock = SystemClock()
    await clock.sleep_until(10)
    assert now >= 10 * NANOSECONDS_PER_MILLISECOND
    assert sleeps == [0.010, 0.001]


async def test_sleep_until_returns_at_once_after_the_deadline(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    """A deadline that has passed needs no sleep."""
    sleeps: list[float] = []

    async def record_sleep(seconds: float) -> None:
        """Note the sleep."""
        sleeps.append(seconds)

    monkeypatch.setattr(time, "perf_counter_ns", lambda: 10 * NANOSECONDS_PER_MILLISECOND)
    monkeypatch.setattr(asyncio, "sleep", record_sleep)
    await SystemClock().sleep_until(10)
    assert sleeps == []
