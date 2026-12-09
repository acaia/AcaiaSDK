"""Runs the attempts to open a link: a failed attempt that may succeed again is repeated."""

from __future__ import annotations

import asyncio
import logging
import time
from collections.abc import Awaitable, Callable
from dataclasses import dataclass
from typing import TypeVar

from acaia_sdk.errors import AcaiaError, AcaiaErrorKind

T = TypeVar("T")

_log = logging.getLogger("acaia_sdk.bluetooth")


@dataclass(frozen=True)
class ConnectionAttemptPolicy:
    """How many times to try to open a link, and how long the tries may take, in seconds."""

    attempts: int
    """The most attempts to make."""

    retry_delay: float
    """How long to wait after a failed attempt before the next one."""

    timeout: float
    """The longest time all attempts and the waits between them may take."""


def is_retryable(error: AcaiaError) -> bool:
    """Whether an attempt that failed with this error may succeed when it is made again."""
    return error.kind is AcaiaErrorKind.CONNECTION_FAILED


async def run_attempts(
    attempt: Callable[[float], Awaitable[T]],
    policy: ConnectionAttemptPolicy,
    *,
    monotonic: Callable[[], float] = time.monotonic,
    sleep: Callable[[float], Awaitable[None]] = asyncio.sleep,
) -> T:
    """Run attempts until one succeeds, one fails for good, the attempts run out, or time is up.

    Args:
        attempt: Makes one attempt. It receives the time left in seconds and must release what it
            opened before it raises. It is cancelled when the time is up.
        policy: The number and the length of the attempts.
        monotonic: The source of time.
        sleep: Waits between two attempts.

    Returns:
        What the successful attempt returned.

    Raises:
        AcaiaError: From the last attempt, or ``CONNECTION_TIMED_OUT`` when the time is up.
    """
    deadline = monotonic() + policy.timeout
    number = 1
    while True:
        try:
            return await _try(attempt, deadline - monotonic())
        except AcaiaError as error:
            left = deadline - monotonic()
            if number >= policy.attempts or not is_retryable(error) or left <= policy.retry_delay:
                raise
            _log.warning("connection attempt %d failed, trying again: %r", number, error)
        await sleep(policy.retry_delay)
        number += 1


async def _try(attempt: Callable[[float], Awaitable[T]], left: float) -> T:
    """Make one attempt within the time left, and turn every failure into an ``AcaiaError``."""
    if left <= 0:
        raise AcaiaError(AcaiaErrorKind.CONNECTION_TIMED_OUT)
    try:
        return await asyncio.wait_for(attempt(left), timeout=left)
    except (asyncio.TimeoutError, TimeoutError) as error:
        raise AcaiaError(AcaiaErrorKind.CONNECTION_TIMED_OUT) from error
