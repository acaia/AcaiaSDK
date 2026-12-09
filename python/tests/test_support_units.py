"""Unit tests of the broadcaster, the connection attempts, the models, and the errors."""

from __future__ import annotations

import asyncio
import gc
import weakref
from decimal import Decimal

import pytest

from acaia_sdk import (
    AcaiaError,
    AcaiaErrorKind,
    BluetoothIssue,
    DiscoveredScale,
    PacketDirection,
    RawPacket,
)
from acaia_sdk._protocol.command import interval_byte
from acaia_sdk._protocol.event_message import (
    BatteryReading,
    EventItem,
    TimerReading,
    WeightReading,
    event_items,
    event_payload,
)
from acaia_sdk._protocol.frame_assembler import FrameAssembler
from acaia_sdk._support.broadcaster import BUFFER_SIZE, Broadcaster
from acaia_sdk._transport.bluetooth_profile import SERVICES, full_uuid, select_service
from acaia_sdk._transport.connection_attempts import ConnectionAttemptPolicy, run_attempts
from acaia_sdk.models import TimerState


class TestBroadcaster:
    """Delivery to any number of update streams."""

    async def test_new_subscriber_gets_the_latest_value_first(self) -> None:
        """A subscriber starts with the most recent value."""
        broadcaster: Broadcaster[int] = Broadcaster()
        broadcaster.send(1)
        broadcaster.send(2)
        stream = broadcaster.stream()
        broadcaster.send(3)
        broadcaster.finish()
        assert [value async for value in stream] == [2, 3]

    async def test_replay_and_finish(self) -> None:
        """A late subscriber gets the replayed values and then the end."""
        broadcaster: Broadcaster[int] = Broadcaster(replay=3)
        for value in range(5):
            broadcaster.send(value)
        broadcaster.finish()
        broadcaster.send(9)
        assert [value async for value in broadcaster.stream()] == [2, 3, 4]

    async def test_slow_subscriber_keeps_the_newest(self) -> None:
        """A subscriber that does not read keeps the newest 64 values."""
        broadcaster: Broadcaster[int] = Broadcaster()
        stream = broadcaster.stream()
        for value in range(100):
            broadcaster.send(value)
        broadcaster.finish()
        values = [value async for value in stream]
        assert len(values) == BUFFER_SIZE
        assert values[-1] == 99

    async def test_waiting_reader_is_woken(self) -> None:
        """A reader that waits receives the next value."""
        broadcaster: Broadcaster[str] = Broadcaster()
        stream = broadcaster.stream()
        reader = asyncio.get_running_loop().create_task(anext(stream))
        await asyncio.sleep(0)
        broadcaster.send("value")
        assert await asyncio.wait_for(reader, 1) == "value"

    async def test_closed_and_released_streams_stop_receiving(self) -> None:
        """``aclose``, ``async with``, and releasing a stream end the subscription."""
        broadcaster: Broadcaster[int] = Broadcaster()
        closed = broadcaster.stream()
        await closed.aclose()
        async with broadcaster.stream() as entered:
            assert broadcaster.subscriber_count == 1
            assert entered is not None
        released = broadcaster.stream()
        del released
        gc.collect()
        assert broadcaster.subscriber_count == 0
        broadcaster.send(1)
        assert [value async for value in closed] == []

    async def test_unreferenced_reading_task_keeps_receiving(self) -> None:
        """A task that waits on a stream survives garbage collection, even when unreferenced."""
        broadcaster: Broadcaster[int] = Broadcaster()
        received: list[int] = []

        async def consume() -> None:
            async for value in broadcaster.stream():
                received.append(value)  # noqa: PERF401 - each value is recorded on arrival.

        # The task is deliberately not stored: only the stream's waiter refers to it.
        asyncio.get_running_loop().create_task(consume())
        await asyncio.sleep(0)
        gc.collect()
        broadcaster.send(1)
        await asyncio.sleep(0)
        gc.collect()
        broadcaster.send(2)
        await asyncio.sleep(0)
        assert received == [1, 2]
        assert broadcaster.subscriber_count == 1
        broadcaster.finish()
        await asyncio.sleep(0)
        assert broadcaster.subscriber_count == 0

    async def test_abandoned_stream_without_reader_is_collected(self) -> None:
        """A stream that nobody waits on and nobody references is released."""
        broadcaster: Broadcaster[int] = Broadcaster()
        stream = broadcaster.stream()
        reader = asyncio.get_running_loop().create_task(anext(stream))
        await asyncio.sleep(0)
        reader.cancel()
        await asyncio.sleep(0)
        assert reader.cancelled()
        reference = weakref.ref(stream)
        del stream, reader
        gc.collect()
        assert reference() is None
        assert broadcaster.subscriber_count == 0


class TestConnectionAttempts:
    """A failed attempt that may succeed again is repeated, within the time limit."""

    POLICY = ConnectionAttemptPolicy(attempts=2, retry_delay=0.0, timeout=1.0)

    async def test_retries_a_failed_connection(self) -> None:
        """CONNECTION_FAILED is followed by a second attempt."""
        calls: list[float] = []

        async def attempt(time_left: float) -> str:
            calls.append(time_left)
            if len(calls) == 1:
                raise AcaiaError(AcaiaErrorKind.CONNECTION_FAILED)
            return "link"

        assert await run_attempts(attempt, self.POLICY) == "link"
        assert len(calls) == 2

    async def test_does_not_retry_other_errors(self) -> None:
        """An error that will not change is raised at once."""
        calls = 0

        async def attempt(_time_left: float) -> str:
            nonlocal calls
            calls += 1
            raise AcaiaError(AcaiaErrorKind.SERVICE_NOT_FOUND)

        with pytest.raises(AcaiaError) as raised:
            await run_attempts(attempt, self.POLICY)
        assert raised.value.kind is AcaiaErrorKind.SERVICE_NOT_FOUND
        assert calls == 1

    async def test_gives_up_after_the_last_attempt(self) -> None:
        """The error of the last attempt is raised."""

        async def attempt(_time_left: float) -> str:
            raise AcaiaError(AcaiaErrorKind.CONNECTION_FAILED)

        with pytest.raises(AcaiaError) as raised:
            await run_attempts(attempt, self.POLICY)
        assert raised.value.kind is AcaiaErrorKind.CONNECTION_FAILED

    async def test_times_out(self) -> None:
        """An attempt that takes too long ends with CONNECTION_TIMED_OUT."""

        async def attempt(_time_left: float) -> str:
            await asyncio.sleep(10)
            return "never"

        policy = ConnectionAttemptPolicy(attempts=2, retry_delay=0.0, timeout=0.05)
        with pytest.raises(AcaiaError) as raised:
            await run_attempts(attempt, policy)
        assert raised.value.kind is AcaiaErrorKind.CONNECTION_TIMED_OUT

    async def test_no_time_left(self) -> None:
        """With no time left, no attempt is made."""
        times = iter([0.0, 5.0, 5.0])

        async def attempt(_time_left: float) -> str:
            return "never"

        with pytest.raises(AcaiaError) as raised:
            await run_attempts(attempt, self.POLICY, monotonic=lambda: next(times))
        assert raised.value.kind is AcaiaErrorKind.CONNECTION_TIMED_OUT


class TestModelsAndErrors:
    """The public values."""

    def test_discovered_scale_needs_a_supported_name(self) -> None:
        """An unsupported name is refused; Umbra and a scale treated as Umbra have no timer."""
        with pytest.raises(ValueError, match="not the name"):
            DiscoveredScale("1", "My Phone")
        assert not DiscoveredScale("1", "UMBRA-1").has_timer
        # The name ACAIAS does not give the model, so the scale is treated as Umbra.
        # ACAIAS-P is Pyxis2.
        assert not DiscoveredScale("1", "ACAIAS-1A2B").has_timer
        assert DiscoveredScale("1", "ACAIAS-P1A2B").has_timer
        assert DiscoveredScale("1", "PEARLS-1").has_timer
        assert DiscoveredScale("1", "PEARL-1", -40) == DiscoveredScale("1", "PEARL-1", -40)

    def test_raw_packet_hex(self) -> None:
        """Packets show their bytes in uppercase hexadecimal."""
        packet = RawPacket(PacketDirection.SENT, bytes((0xEF, 0xDD, 0x00)))
        assert packet.hex_string == "EF DD 00"
        assert packet.timestamp.tzinfo is not None

    def test_error_messages(self) -> None:
        """Every error has an English sentence; an issue goes only with Bluetooth errors."""
        for kind in AcaiaErrorKind:
            if kind is not AcaiaErrorKind.BLUETOOTH_UNAVAILABLE:
                assert str(AcaiaError(kind)).endswith(".")
        error = AcaiaError.bluetooth_unavailable(BluetoothIssue.POWERED_OFF)
        assert str(error) == "Bluetooth is switched off."
        assert repr(error) == "AcaiaError(BLUETOOTH_UNAVAILABLE, POWERED_OFF)"
        assert repr(AcaiaError(AcaiaErrorKind.NOT_CONNECTED)) == "AcaiaError(NOT_CONNECTED)"
        with pytest.raises(ValueError, match="Bluetooth issue"):
            AcaiaError(AcaiaErrorKind.BLUETOOTH_UNAVAILABLE)
        with pytest.raises(ValueError, match="Bluetooth issue"):
            AcaiaError(AcaiaErrorKind.NOT_CONNECTED, BluetoothIssue.UNSUPPORTED)


class TestProtocolDetails:
    """Details of the protocol layer that the vectors do not cover."""

    @pytest.mark.parametrize(
        ("seconds", "unit", "expected"),
        [
            (0.1, 0.1, 1),
            (0.3, 0.1, 3),
            (0.04, 0.1, 1),
            (-1.0, 0.1, 1),
            (float("nan"), 0.1, 1),
            (25.5, 0.1, 255),
            (100.0, 0.1, 255),
            (20.0, 10.0, 2),
            (25.0, 10.0, 3),
        ],
    )
    def test_interval_byte(self, seconds: float, unit: float, expected: int) -> None:
        """Intervals are rounded to their unit and kept between 1 and 255."""
        assert interval_byte(seconds, unit) == expected

    def test_event_payload_round_trip(self) -> None:
        """The simulator's encoding reads back as the same items."""
        items: list[EventItem] = [
            WeightReading(raw_value=1263, decimal_places=1, is_stable=False, is_negative=True),
            TimerReading(minutes=1, seconds=2, tenths=3, state=TimerState.STOPPED),
            BatteryReading(55),
        ]
        assert event_items(event_payload(items), timer_length=4) == items

    def test_weight_values(self) -> None:
        """A zero weight is never negative."""
        zero = WeightReading(raw_value=0, decimal_places=2, is_stable=True, is_negative=True)
        assert str(zero.value) == "0.00"
        assert zero.value == Decimal(0)

    def test_assembler_is_a_value(self) -> None:
        """Feeding returns a new assembler and leaves the original unchanged."""
        empty = FrameAssembler()
        partial, outputs = empty.feed(b"\xef\xdd\x0c")
        assert outputs == []
        assert empty.buffer == b""
        assert partial.buffer == b"\xef\xdd\x0c"
        assert FrameAssembler().feed(b"\x00\xef")[0].buffer == b"\xef"
        assert FrameAssembler().feed(b"")[0].buffer == b""

    def test_service_selection(self) -> None:
        """The service is the first one of the table that the device offers."""
        assert full_uuid("2A80") == "00002a80-0000-1000-8000-00805f9b34fb"
        assert select_service(["180A", "1820"]) == SERVICES[0]
        assert select_service([SERVICES[2].service.upper(), "1820"]) == SERVICES[0]
        assert select_service([SERVICES[2].service]) == SERVICES[2]
        assert select_service(["180F"]) is None
