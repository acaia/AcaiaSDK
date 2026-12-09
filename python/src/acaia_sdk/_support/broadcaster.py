"""Delivers a sequence of values to any number of asynchronous iterators."""

from __future__ import annotations

import asyncio
import weakref
from collections import deque
from types import TracebackType
from typing import Generic, TypeVar

T = TypeVar("T")

#: The number of unread values a subscriber keeps. A subscriber that reads slowly keeps the newest.
BUFFER_SIZE = 64


class UpdateStream(Generic[T]):
    """An asynchronous iterator over the values a scale delivers.

    It first yields the most recent value, then each later one, and ends when the connection
    ends. A subscriber that reads slowly keeps only the newest 64 values. Leave the ``async for``
    loop, or call ``aclose()``, to stop receiving values. It can also be used with ``async with``.
    """

    def __init__(
        self,
        initial: list[T],
        *,
        finished: bool,
        waiting: set[UpdateStream[T]] | None = None,
    ) -> None:
        """Create a stream that starts with recent values.

        Args:
            initial: The values to yield first.
            finished: Whether the stream ends after them.
            waiting: The broadcaster's set of streams with a waiting reader. The stream is in
                it while a reader waits, which keeps the stream, and through its waiter the
                reading task, alive.
        """
        self._pending: deque[T] = deque(initial, maxlen=BUFFER_SIZE)
        self._finished = finished
        self._waiter: asyncio.Future[None] | None = None
        self._waiting = waiting if waiting is not None else set()

    def __aiter__(self) -> UpdateStream[T]:
        """Return this stream."""
        return self

    async def __anext__(self) -> T:
        """Wait for the next value.

        Raises:
            StopAsyncIteration: When the stream has ended and every value has been read.
        """
        while not self._pending:
            if self._finished:
                raise StopAsyncIteration
            self._waiter = asyncio.get_running_loop().create_future()
            self._waiting.add(self)
            try:
                await self._waiter
            finally:
                self._waiting.discard(self)
                self._waiter = None
        return self._pending.popleft()

    async def aclose(self) -> None:
        """Stop receiving values. Values not yet read are dropped."""
        self._clear_and_close()

    async def __aenter__(self) -> UpdateStream[T]:
        """Return this stream."""
        return self

    async def __aexit__(
        self,
        exc_type: type[BaseException] | None,
        exc: BaseException | None,
        traceback: TracebackType | None,
    ) -> None:
        """Close the stream."""
        self._close()

    def _deliver(self, value: T) -> None:
        """Queue a value and wake the reader."""
        if not self._finished:
            self._pending.append(value)
            self._wake()

    def _close(self) -> None:
        """End the stream after the values already queued."""
        self._finished = True
        self._wake()

    def _clear_and_close(self) -> None:
        """End the stream at once."""
        self._pending.clear()
        self._close()

    def _wake(self) -> None:
        """Wake a reader that waits for a value."""
        if self._waiter is not None and not self._waiter.done():
            self._waiter.set_result(None)


class Broadcaster(Generic[T]):
    """Delivers a sequence of values to any number of ``UpdateStream`` subscribers.

    A new subscriber first receives the most recent values: one by default, or as many as the
    broadcaster was created to replay. Every method must be called on the event loop's thread.

    Subscribers are held weakly, so that a stream nobody reads any more can be collected. While
    a reader waits inside ``__anext__``, the broadcaster also holds that stream strongly: the
    stream holds the waiter, and the waiter holds the waiting task. A task that reads a stream
    therefore keeps receiving values even when nothing else references the task.
    """

    def __init__(self, replay: int = 1) -> None:
        """Create a broadcaster.

        Args:
            replay: The number of recent values a new subscriber receives first.
        """
        self._recent: deque[T] = deque(maxlen=replay)
        self._subscribers: weakref.WeakSet[UpdateStream[T]] = weakref.WeakSet()
        self._waiting: set[UpdateStream[T]] = set()
        self._is_finished = False

    @property
    def subscriber_count(self) -> int:
        """The number of open subscriptions."""
        return sum(1 for stream in self._subscribers if not stream._finished)

    def stream(self) -> UpdateStream[T]:
        """Open a subscription.

        Returns:
            A stream that yields the recent values, then every later one, and ends when the
            broadcaster finishes.
        """
        stream = UpdateStream(list(self._recent), finished=self._is_finished, waiting=self._waiting)
        if not self._is_finished:
            self._subscribers.add(stream)
        return stream

    def send(self, value: T) -> None:
        """Deliver a value to every subscriber. Ignored after ``finish()``."""
        if self._is_finished:
            return
        self._recent.append(value)
        for stream in list(self._subscribers):
            stream._deliver(value)

    def finish(self) -> None:
        """End every subscription. Later subscribers receive the recent values and then the end."""
        self._is_finished = True
        for stream in list(self._subscribers):
            stream._close()
        self._subscribers.clear()
