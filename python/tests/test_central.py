"""AcaiaCentral, end to end against the simulated scale in real time, and on a fake transport."""

from __future__ import annotations

import asyncio
from collections.abc import AsyncIterator
from contextlib import aclosing
from decimal import Decimal

import pytest

from acaia_sdk import (
    AcaiaCentral,
    AcaiaError,
    AcaiaErrorKind,
    AcaiaScale,
    BluetoothIssue,
    ConnectionState,
    DisconnectReason,
    DiscoveredScale,
    EventIntervals,
    PacketDirection,
    RawPacket,
    ScaleTimer,
    TimerState,
    UpdateStream,
)
from acaia_sdk._simulator.transport import SimulatedTransport
from acaia_sdk._transport.base import TransportDiscovery
from tests.support import ONYX_EVENT, FakeLink, FakeTransport, ManualClock, first, settle


def is_connected(scale: AcaiaScale) -> bool:
    """Whether a scale is connected, read without narrowing by the type checker."""
    return scale.is_connected


async def discover(central: AcaiaCentral) -> DiscoveredScale:
    """The first scale a scan reports. The scan ends before the function returns."""
    async with aclosing(central.scan()) as scan:
        return await asyncio.wait_for(anext(scan), 2)


class TestSimulated:
    """The simulated Onyx, running on the system clock."""

    async def test_scan_finds_the_simulated_onyx(self) -> None:
        """The scan reports one Onyx with a timer."""
        found = await discover(AcaiaCentral.simulated())
        assert found.name == "ACAIAM-O SIMULATED"
        assert found.has_timer
        assert found.rssi == -50

    async def test_connect_read_and_disconnect(self) -> None:
        """Connect, read a weight and the status, and disconnect cleanly."""
        central = AcaiaCentral.simulated()
        found = await discover(central)
        async with await central.connect(found) as scale:
            assert scale.is_connected
            weight = await first(scale.weight_updates())
            assert weight.decimal_places == 1
            await scale.request_status()
            status = await first(scale.status_updates())
            assert status.battery_percent == 87
            assert status.unit is None
            assert await first(scale.battery_updates()) == 87
            states = scale.connection_states()
        assert not is_connected(scale)
        assert [state async for state in states][-1] == ConnectionState.disconnected(
            DisconnectReason.REQUESTED
        )

    async def test_timer_runs_stops_and_resets(self) -> None:
        """The timer commands take effect on the simulated scale."""
        central = AcaiaCentral.simulated()
        scale = await central.connect(await discover(central), EventIntervals(weight=0.1))
        await scale.start_timer()
        await _wait_for_timer(scale.timer_updates(), TimerState.RUNNING)
        await scale.stop_timer()
        await _wait_for_timer(scale.timer_updates(), TimerState.STOPPED)
        await scale.reset_timer()
        await _wait_for_timer(scale.timer_updates(), TimerState.READY)
        packets = [packet async for packet in _until_closed(scale)]
        sent = [p for p in packets if p.direction is PacketDirection.SENT]
        assert [p.data[3:5] for p in sent if p.data[2] == 0x0D] == [
            b"\x00\x00",
            b"\x01\x02",
            b"\x02\x01",
        ]

    async def test_tare_brings_the_weight_to_zero(self) -> None:
        """A constant load reads as 50 g until tare, then as zero."""
        central = AcaiaCentral._create(SimulatedTransport(load=lambda _elapsed: 500))
        async with await central.connect(await discover(central)) as scale:
            weights = scale.weight_updates()
            for _ in range(20):
                if (await first(weights)).value == Decimal("50.0"):
                    break
            else:
                pytest.fail("the load did not reach the scale")
            await scale.tare()
            for _ in range(20):
                if (await first(weights)).value == 0:
                    break
            else:
                pytest.fail("the weight did not return to zero")

    async def test_unknown_scale_is_not_found(self) -> None:
        """A scale that the simulated transport did not report cannot be connected."""
        central = AcaiaCentral.simulated()
        with pytest.raises(AcaiaError) as raised:
            await central.connect(DiscoveredScale("not-scanned", "ACAIAM-O SIMULATED"))
        assert raised.value.kind is AcaiaErrorKind.SCALE_NOT_FOUND


async def _wait_for_timer(timers: UpdateStream[ScaleTimer], state: TimerState) -> None:
    """Read timer updates until one has the given state."""
    for _ in range(40):
        reading = await first(timers)
        if reading.state is state:
            return
    pytest.fail(f"the timer did not reach {state}")


async def _until_closed(scale: AcaiaScale) -> AsyncIterator[RawPacket]:
    """Disconnect a scale and yield its replayed raw packets."""
    packets = scale.raw_packets()
    await scale.disconnect()
    async for packet in packets:
        yield packet


class TestFakeTransport:
    """The central on a transport whose behaviour the test sets."""

    async def test_scan_skips_unsupported_names(self) -> None:
        """Only supported scales are reported, and the transport scan is closed."""
        transport = FakeTransport(
            [TransportDiscovery("1", "My Phone", None), TransportDiscovery("2", "PEARLS-1", -60)]
        )
        central = AcaiaCentral._create(transport)
        found = [scale async for scale in central.scan()]
        assert found == [DiscoveredScale("2", "PEARLS-1", -60)]
        assert transport.scan_closed

    async def test_scan_error_is_raised(self) -> None:
        """A transport that cannot scan ends the scan with its error."""
        transport = FakeTransport([])
        transport.scan_error = AcaiaError.bluetooth_unavailable(BluetoothIssue.POWERED_OFF)
        with pytest.raises(AcaiaError) as raised:
            await discover(AcaiaCentral._create(transport))
        assert raised.value.issue is BluetoothIssue.POWERED_OFF

    async def test_connect_runs_the_session_on_the_link(self) -> None:
        """The scale the central returns runs on the transport's link."""
        clock = ManualClock()
        link = FakeLink(clock)
        transport = FakeTransport([TransportDiscovery("1", "ACAIAM-O1", None)], link)
        central = AcaiaCentral._create(transport, clock=clock)
        connecting = asyncio.get_running_loop().create_task(
            central.connect(DiscoveredScale("1", "ACAIAM-O1"))
        )
        await settle()
        link.push(ONYX_EVENT)
        await clock.advance(150)
        scale = await connecting
        assert scale.is_connected
        await scale.disconnect()

    async def test_connect_error_is_raised(self) -> None:
        """A transport that cannot connect raises its error."""
        central = AcaiaCentral._create(FakeTransport([]))
        with pytest.raises(AcaiaError) as raised:
            await central.connect(DiscoveredScale("1", "ACAIAM-O1"))
        assert raised.value.kind is AcaiaErrorKind.SCALE_NOT_FOUND


def test_bluetooth_central_can_be_created() -> None:
    """The Bluetooth central is created without touching Bluetooth until it scans."""
    assert isinstance(AcaiaCentral(), AcaiaCentral)
