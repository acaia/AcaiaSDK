"""AcaiaScale on a fake link and a manual clock."""

from __future__ import annotations

import asyncio
import itertools
from decimal import Decimal

import pytest

from acaia_sdk import (
    AcaiaError,
    AcaiaErrorKind,
    ConnectionState,
    DisconnectReason,
    EventIntervals,
    PacketDirection,
    ScaleStatus,
    ScaleTimer,
    TimerState,
    Weight,
    WeightUnit,
)
from acaia_sdk._protocol.command import (
    Heartbeat,
    Identify,
    NotificationRequest,
    StatusRequest,
    Tare,
    TimerAction,
    TimerCommand,
)
from acaia_sdk._protocol.frame import Frame, MessageType
from acaia_sdk.scale import AcaiaScale
from tests.support import (
    ONYX_EVENT,
    ONYX_EVENT_RUNNING,
    ManualClock,
    connected_scale,
    first,
    make_scale,
    settle,
)

STATUS_OUNCES_AT_2 = Frame(MessageType.STATUS, bytes((0x03, 0x5A, 0x05))).data


async def test_start_runs_the_connection_sequence() -> None:
    """Identify, then the notification request, then connected."""
    clock = ManualClock()
    scale, link = await connected_scale(clock)
    assert scale.is_connected
    assert link.written() == [
        Identify().frame.data,
        NotificationRequest.of(EventIntervals()).frame.data,
    ]
    assert await first(scale.connection_states()) == ConnectionState.connected()
    assert scale.id == "AA:BB"
    assert scale.name == "ACAIAM-O1A2B"
    assert scale.has_timer
    await scale.disconnect()


async def test_heartbeat_for_prochbt_names() -> None:
    """A scale whose name begins with PROCHBT gets the heartbeat first and every 2 seconds."""
    clock = ManualClock()
    scale, link = await connected_scale(clock, "PROCHBT001")
    assert link.written()[0] == Heartbeat().frame.data
    link.push(ONYX_EVENT)
    await clock.advance(1_900)
    link.push(ONYX_EVENT)
    await clock.advance(100)
    assert link.written().count(Heartbeat().frame.data) == 2
    await scale.disconnect()


async def test_starting_twice_fails() -> None:
    """A scale runs its connection sequence once."""
    scale, _ = await connected_scale(ManualClock())
    with pytest.raises(AcaiaError) as raised:
        await scale._start()
    assert raised.value.kind is AcaiaErrorKind.CONNECTION_FAILED
    await scale.disconnect()


async def test_streams_deliver_weight_timer_and_battery() -> None:
    """The readings arrive through the streams, the latest value first."""
    clock = ManualClock()
    scale, link = await connected_scale(clock)
    weights = scale.weight_updates()
    assert await first(weights) == Weight(Decimal("2.6"), WeightUnit.GRAMS, 1, is_stable=True)
    assert await first(scale.timer_updates()) == ScaleTimer(0.0, TimerState.READY)
    link.push(ONYX_EVENT_RUNNING)
    await settle()
    assert (await first(weights)).value == Decimal("3.0")
    link.push(Frame(MessageType.STATUS, bytes((0x02, 0xE5))).data)
    await settle()
    assert await first(scale.battery_updates()) == 100
    await scale.disconnect()


async def test_battery_is_published_when_it_changes() -> None:
    """The same level twice is delivered once."""
    clock = ManualClock()
    scale, link = await connected_scale(clock)
    batteries = scale.battery_updates()
    for level in (0x50, 0x50, 0x51):
        link.push(Frame(MessageType.STATUS, bytes((0x02, level))).data)
    await settle()
    assert [await first(batteries), await first(batteries)] == [0x50, 0x51]
    await scale.disconnect()


async def test_status_carries_the_unit_on_models_that_report_it() -> None:
    """Lunar reports the unit at byte 2; Onyx does not report it."""
    clock = ManualClock()
    lunar, link = await connected_scale(clock, "LUNAR-1A2B")
    link.push(STATUS_OUNCES_AT_2)
    await settle()
    assert await first(lunar.status_updates()) == ScaleStatus(90, WeightUnit.OUNCES)
    onyx, onyx_link = await connected_scale(clock)
    onyx_link.push(STATUS_OUNCES_AT_2)
    await settle()
    assert await first(onyx.status_updates()) == ScaleStatus(90, None)
    await lunar.disconnect()
    await onyx.disconnect()


async def test_commands_are_written() -> None:
    """Tare, status request, and the intervals are written in order."""
    clock = ManualClock()
    scale, link = await connected_scale(clock)
    await scale.tare()
    await scale.request_status()
    await scale.set_event_intervals(EventIntervals(weight=0.5))
    await settle()
    assert link.written()[2:] == [
        Tare().frame.data,
        StatusRequest().frame.data,
        NotificationRequest(weight=5, battery=2, timer=5).frame.data,
    ]
    await scale.disconnect()


async def test_commands_queued_right_before_disconnect_are_dropped() -> None:
    """Pins the current behaviour, shared with the other SDKs: disconnecting does not drain.

    A command returns once queued. Disconnecting in the same step of the event loop ends the
    writer before it runs, so the command is never written. Change this test only together
    with the documentation of the commands and of ``disconnect()``.
    """
    clock = ManualClock()
    scale, link = await connected_scale(clock)
    before = link.written()
    await scale.tare()
    await scale.reset_timer()
    await scale.disconnect()
    await settle()
    assert link.written() == before
    assert Tare().frame.data not in link.written()


async def test_raw_packets_replay_the_connection_sequence() -> None:
    """A late subscriber sees the identify command and the first notification."""
    clock = ManualClock()
    scale, _ = await connected_scale(clock)
    packets = scale.raw_packets()
    sent = await first(packets)
    assert sent.direction is PacketDirection.SENT
    assert sent.hex_string.startswith("EF DD 0B 30 31")
    assert (await first(packets)).direction is PacketDirection.RECEIVED
    await scale.disconnect()


async def test_commands_fail_after_disconnect() -> None:
    """Every command raises NOT_CONNECTED after the connection ended."""
    scale, link = await connected_scale(ManualClock())
    await scale.disconnect()
    await scale.disconnect()
    assert link.close_count == 1
    assert not scale.is_connected
    commands = (
        scale.tare,
        scale.start_timer,
        scale.stop_timer,
        scale.reset_timer,
        scale.request_status,
    )
    for command in commands:
        with pytest.raises(AcaiaError) as raised:
            await command()
        assert raised.value.kind is AcaiaErrorKind.NOT_CONNECTED
    with pytest.raises(AcaiaError):
        await scale.set_event_intervals(EventIntervals())


async def test_streams_end_with_the_connection() -> None:
    """The last state is disconnected, and a stream opened later yields the last value."""
    scale, _ = await connected_scale(ManualClock())
    states = scale.connection_states()
    weights = scale.weight_updates()
    await scale.disconnect()
    assert [state async for state in states] == [
        ConnectionState.connected(),
        ConnectionState.disconnected(DisconnectReason.REQUESTED),
    ]
    assert len([weight async for weight in weights]) == 1
    assert len([weight async for weight in scale.weight_updates()]) == 1


async def test_async_with_disconnects() -> None:
    """Leaving ``async with`` disconnects the scale."""
    scale, link = await connected_scale(ManualClock())
    async with scale as entered:
        assert entered is scale
    assert link.close_count == 1


async def test_link_drop_is_a_lost_connection() -> None:
    """When the link drops, the state becomes disconnected with CONNECTION_LOST."""
    scale, link = await connected_scale(ManualClock())
    states = scale.connection_states()
    link.drop()
    await settle()
    assert [state async for state in states][-1] == ConnectionState.disconnected(
        DisconnectReason.CONNECTION_LOST
    )


async def test_silence_is_a_lost_connection() -> None:
    """5 seconds without a frame end the connection."""
    clock = ManualClock()
    scale, _ = await connected_scale(clock)
    await clock.advance(5_000, step=100)
    assert not scale.is_connected
    assert await anext(scale.connection_states()) == ConnectionState.disconnected(
        DisconnectReason.CONNECTION_LOST
    )


async def test_failed_write_is_a_lost_connection() -> None:
    """A write that fails ends the connection."""
    scale, link = await connected_scale(ManualClock())
    link.fail_writes = True
    await scale.tare()
    await settle()
    assert not scale.is_connected


async def test_silent_scale_fails_the_connection() -> None:
    """A scale that never answers makes the connection attempt fail with CONNECTION_LOST."""
    clock = ManualClock()
    scale, link = make_scale(clock)
    start = asyncio.get_running_loop().create_task(scale._start())
    await clock.advance(5_000, step=100)
    with pytest.raises(AcaiaError) as raised:
        await start
    assert raised.value.kind is AcaiaErrorKind.CONNECTION_LOST
    assert link.close_count == 1
    assert link.written().count(Identify().frame.data) == 5


async def test_cancelled_connection_closes_the_link() -> None:
    """Cancelling the connection attempt closes the link and raises CancelledError."""
    clock = ManualClock()
    scale, link = make_scale(clock)
    start = asyncio.get_running_loop().create_task(scale._start())
    await settle()
    start.cancel()
    with pytest.raises(asyncio.CancelledError):
        await start
    assert link.close_count == 1
    assert await anext(scale.connection_states()) == ConnectionState.disconnected(
        DisconnectReason.REQUESTED
    )


async def test_rejected_frame_is_skipped() -> None:
    """A frame with a wrong checksum is skipped and the next one is read."""
    clock = ManualClock()
    scale, link = await connected_scale(clock)
    link.push(ONYX_EVENT[:-1] + b"\x00" + ONYX_EVENT_RUNNING)
    await settle()
    assert (await first(scale.timer_updates())).state is TimerState.RUNNING
    await scale.disconnect()


class TestTimerCommands:
    """Section 5.5: the counter, the spacing, and scales without a timer."""

    @staticmethod
    def timer_writes(link_writes: list[tuple[int, bytes]]) -> list[tuple[int, bytes]]:
        """The timer commands among the writes."""
        return [(time, data) for time, data in link_writes if data[2] == MessageType.TIMER]

    async def test_timer_commands_are_spaced_250_ms(self) -> None:
        """Timer commands sent at once are written at least 250 ms apart, in order."""
        clock = ManualClock()
        scale, link = await connected_scale(clock)
        await scale.stop_timer()
        await scale.reset_timer()
        await scale.start_timer()
        await scale.tare()
        await clock.advance(1_000)
        writes = self.timer_writes(link.writes)
        assert [data for _, data in writes] == [
            TimerCommand(TimerAction.STOP, 0).frame.data,
            TimerCommand(TimerAction.RESET, 1).frame.data,
            TimerCommand(TimerAction.START, 2).frame.data,
        ]
        times = [time for time, _ in writes]
        assert all(later - earlier >= 250 for earlier, later in itertools.pairwise(times))
        assert times[-1] - times[0] <= 520
        await scale.disconnect()

    async def test_spacing_allows_for_the_whole_millisecond_clock(self) -> None:
        """Two times the clock gives 250 ms apart can be almost a millisecond closer."""
        clock = ManualClock()
        scale, link = await connected_scale(clock)
        await scale.stop_timer()
        await scale.reset_timer()
        await clock.advance(500, step=1)
        times = [time for time, _ in self.timer_writes(link.writes)]
        assert times[1] - times[0] == 251
        await scale.disconnect()

    async def test_spacing_counts_from_the_previous_timer_command(self) -> None:
        """A timer command long after the previous one is written at once."""
        clock = ManualClock()
        scale, link = await connected_scale(clock)
        await scale.start_timer()
        await settle()
        link.push(ONYX_EVENT)
        await clock.advance(400)
        await scale.stop_timer()
        await settle()
        times = [time for time, _ in self.timer_writes(link.writes)]
        assert times[1] - times[0] == 400
        await scale.disconnect()

    async def test_no_timer_commands_for_umbra(self) -> None:
        """A scale without a timer receives no timer command, and the methods do nothing."""
        clock = ManualClock()
        scale, link = await connected_scale(clock, "UMBRA-1A2B")
        assert not scale.has_timer
        await scale.start_timer()
        await scale.stop_timer()
        await scale.reset_timer()
        await clock.advance(500)
        assert self.timer_writes(link.writes) == []
        await scale.disconnect()


def test_timer_command_spacing_constant() -> None:
    """The spacing of section 5.5."""
    assert AcaiaScale.TIMER_COMMAND_SPACING == 250
