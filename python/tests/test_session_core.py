"""Unit tests of the session core. Time is a parameter: nothing sleeps."""

from __future__ import annotations

import pytest

from acaia_sdk import EventIntervals, TimerState, WeightUnit
from acaia_sdk._protocol.command import (
    Heartbeat,
    Identify,
    NotificationRequest,
    TimerAction,
    TimerCommand,
)
from acaia_sdk._protocol.event_message import (
    TimerReading,
    WeightReading,
    event_payload,
)
from acaia_sdk._protocol.frame import Frame, MessageType
from acaia_sdk._protocol.frame_assembler import FrameFailure
from acaia_sdk._protocol.scale_model import ScaleModel
from acaia_sdk._protocol.status_message import StatusReading
from acaia_sdk._session.core import (
    BatteryEvent,
    Effect,
    FrameRejected,
    Lost,
    Ready,
    Report,
    Send,
    SessionCore,
    SessionTiming,
    StatusEvent,
    TimerEvent,
    WeightEvent,
)
from tests.support import ONYX_EVENT

NOTIFICATION_REQUEST = NotificationRequest.of(EventIntervals())


def started(model: ScaleModel = ScaleModel.ONYX, *, heartbeat: bool = False) -> SessionCore:
    """A session that has sent its first identify command at time 0."""
    core = SessionCore(model, sends_heartbeat=heartbeat)
    core.start(0)
    return core


def sends(*commands: object) -> list[Effect]:
    """The effects that send the commands."""
    return [Send(command) for command in commands]  # type: ignore[arg-type]


def reports(effects: list[Effect]) -> list[object]:
    """The events among the effects."""
    return [effect.event for effect in effects if isinstance(effect, Report)]


def event_frame(*items: WeightReading | TimerReading) -> bytes:
    """An event message frame with the given items."""
    return Frame(MessageType.EVENT, event_payload(list(items))).data


def short_timer(minutes: int, seconds: int, tenths: int) -> TimerReading:
    """A timer reading without a state byte."""
    return TimerReading(minutes=minutes, seconds=seconds, tenths=tenths, state=None)


def timer_message(action: int) -> bytes:
    """A timer message frame from a Pyxis2."""
    return Frame(MessageType.TIMER, bytes((0x00, action))).data


def status_frame(payload: bytes) -> bytes:
    """A status message frame."""
    return Frame(MessageType.STATUS, payload).data


class TestConnectionSequence:
    """Section 4: identify, notification request, heartbeat, and readiness."""

    def test_start_sends_identify(self) -> None:
        """A scale that needs no heartbeat gets the identify command only."""
        assert SessionCore(ScaleModel.ONYX).start(0) == sends(Identify())

    def test_start_sends_heartbeat_then_identify(self) -> None:
        """A scale that needs the heartbeat gets it before the identify command."""
        core = SessionCore(ScaleModel.PEARL_OR_LUNAR, sends_heartbeat=True)
        assert core.start(0) == sends(Heartbeat(), Identify())

    def test_start_twice_does_nothing(self) -> None:
        """The connection sequence runs once."""
        core = started()
        assert core.start(10) == []

    def test_notification_request_after_150_ms(self) -> None:
        """The notification request follows the identify command after 150 ms."""
        core = started()
        assert core.advance(149) == []
        assert core.advance(150) == sends(NOTIFICATION_REQUEST)
        assert core.advance(160) == []

    def test_notification_request_carries_intervals(self) -> None:
        """The connection sequence asks for the intervals the session was given."""
        intervals = EventIntervals(weight=0.5, timer=0.2, battery=60)
        core = SessionCore(ScaleModel.ONYX, intervals=intervals)
        core.start(0)
        assert core.advance(150) == sends(NotificationRequest(weight=5, battery=6, timer=2))

    def test_identify_repeats_until_the_scale_answers(self) -> None:
        """Identify is sent again every second while the scale is silent."""
        core = started()
        core.advance(150)
        assert core.advance(999) == []
        assert core.advance(1_000) == sends(Identify())
        assert core.advance(1_150) == sends(NOTIFICATION_REQUEST)
        assert core.advance(2_000) == sends(Identify())

    def test_identify_is_sent_once_to_a_scale_that_answers(self) -> None:
        """A frame stops the identify retries."""
        core = started()
        core.advance(150)
        core.receive(ONYX_EVENT, 200)
        assert core.advance(1_000) == []
        assert core.advance(3_000) == []

    def test_identify_repeats_alongside_the_heartbeat(self) -> None:
        """The heartbeat and the identify retry are independent."""
        core = started(ScaleModel.PEARL_OR_LUNAR, heartbeat=True)
        core.advance(150)
        assert core.advance(1_000) == sends(Identify())
        assert core.advance(2_000) == sends(Identify(), Heartbeat())

    def test_ready_needs_the_notification_request_and_a_frame(self) -> None:
        """Ready comes once both happened, in either order."""
        core = started()
        assert Ready() not in reports(core.receive(ONYX_EVENT, 100))
        assert reports(core.advance(150)) == [Ready()]
        assert Ready() not in reports(core.receive(ONYX_EVENT, 200))

    def test_frame_after_the_notification_request_makes_ready(self) -> None:
        """Ready is the first event of the first frame after the notification request."""
        core = started()
        core.advance(150)
        assert reports(core.receive(ONYX_EVENT, 200))[0] == Ready()


class TestHeartbeatAndLiveness:
    """Section 4 and 5.1: heartbeats and the liveness timeout."""

    def test_heartbeat_repeats_every_2_seconds(self) -> None:
        """A scale whose name begins with PROCHBT gets a heartbeat every 2 seconds."""
        core = started(ScaleModel.PEARL_OR_LUNAR, heartbeat=True)
        core.advance(150)
        core.receive(ONYX_EVENT, 200)
        assert core.advance(1_999) == []
        assert core.advance(2_000) == sends(Heartbeat())
        core.receive(ONYX_EVENT, 3_000)
        assert core.advance(4_000) == sends(Heartbeat())

    def test_no_heartbeat_for_other_scales(self) -> None:
        """Other scales never get the heartbeat."""
        core = started()
        core.advance(150)
        for now in range(200, 4_800, 200):
            core.receive(ONYX_EVENT, now)
            assert Send(Heartbeat()) not in core.advance(now)

    def test_late_heartbeat_does_not_burst(self) -> None:
        """A late heartbeat is sent once, and the next one follows 2 seconds later."""
        core = started(ScaleModel.PEARL_OR_LUNAR, heartbeat=True)
        core.advance(150)
        core.receive(ONYX_EVENT, 200)
        core.receive(ONYX_EVENT, 4_000)
        assert core.advance(4_500) == sends(Heartbeat())
        assert core.advance(6_499) == []

    def test_lost_after_5_seconds_without_a_frame(self) -> None:
        """The session ends when no valid frame arrives for 5 seconds."""
        core = started()
        core.advance(150)
        core.receive(ONYX_EVENT, 1_000)
        assert core.advance(5_999) == []
        assert core.advance(6_000) == [Report(Lost())]
        assert core.advance(7_000) == []
        assert core.next_deadline is None

    def test_rejected_frame_does_not_count_as_data(self) -> None:
        """A frame with a wrong checksum is reported and does not keep the session alive."""
        core = started()
        core.advance(150)
        bad = bytearray(ONYX_EVENT)
        bad[-1] ^= 0xFF
        assert reports(core.receive(bytes(bad), 100)) == [
            FrameRejected(FrameFailure.CHECKSUM_MISMATCH)
        ]
        assert core.advance(5_000) == [Report(Lost())]

    def test_next_deadline_is_the_earliest_work(self) -> None:
        """The next deadline is the soonest of the pending work."""
        idle = SessionCore(ScaleModel.PEARL_OR_LUNAR, sends_heartbeat=True)
        assert idle.next_deadline is None
        core = idle
        core.start(0)
        assert core.next_deadline == 150
        core.advance(150)
        assert core.next_deadline == 1_000
        core.receive(ONYX_EVENT, 200)
        assert core.next_deadline == 2_000
        core.advance(2_000)
        assert core.next_deadline == 4_000

    def test_closed_session_has_no_effects(self) -> None:
        """An idle or closed session does nothing."""
        idle = SessionCore(ScaleModel.ONYX)
        assert idle.receive(ONYX_EVENT, 0) == []
        assert idle.advance(10_000) == []
        core = started()
        core.close()
        assert core.receive(ONYX_EVENT, 0) == []
        assert core.advance(10_000) == []

    def test_timing_can_be_replaced(self) -> None:
        """Shorter time constants apply to every step."""
        timing = SessionTiming(
            heartbeat_interval=20,
            notification_request_delay=5,
            liveness_timeout=50,
            identify_retry_interval=10,
        )
        core = SessionCore(ScaleModel.ONYX, timing=timing)
        core.start(0)
        assert core.advance(5) == sends(NOTIFICATION_REQUEST)
        assert core.advance(10) == sends(Identify())
        assert core.advance(50) == [Report(Lost())]


class TestReadings:
    """Sections 6 and 7: what the session reports for each model."""

    def test_frame_in_parts(self) -> None:
        """A frame split over notifications is reported once complete."""
        core = started()
        core.advance(150)
        assert core.receive(ONYX_EVENT[:5], 100) == []
        events = reports(core.receive(ONYX_EVENT[5:], 110))
        assert events[0] == Ready()
        assert isinstance(events[1], WeightEvent)
        assert isinstance(events[2], TimerEvent)

    def test_timer_without_state_and_battery_item(self) -> None:
        """A 3-byte timer item is followed by a battery item on most models."""
        core = started(ScaleModel.LUNAR)
        core.advance(150)
        frame = Frame(MessageType.EVENT, bytes((0x07, 0x07, 0x01, 0x02, 0x03, 0x06, 0x55))).data
        events = reports(core.receive(frame, 200))
        assert events[1:] == [TimerEvent(short_timer(1, 2, 3)), BatteryEvent(0x55)]

    def test_status_reports_battery_and_status(self) -> None:
        """A status message reports the battery level and the status."""
        core = started()
        events = reports(core.receive(status_frame(bytes((0x03, 0x5A, 0x05))), 100))
        assert events == [BatteryEvent(90), StatusEvent(StatusReading(90, None))]

    @pytest.mark.parametrize(
        "model", [ScaleModel.COSMO, ScaleModel.PYXIS_2, ScaleModel.UMBRA, ScaleModel.OTHER]
    )
    def test_status_unit_at_byte_4(self, model: ScaleModel) -> None:
        """The Umbra family has the unit at byte 4."""
        core = started(model)
        events = reports(core.receive(status_frame(bytes((0x05, 0x5A, 0x00, 0x00, 0x05))), 100))
        assert events[-1] == StatusEvent(StatusReading(90, WeightUnit.OUNCES))

    @pytest.mark.parametrize("model", [ScaleModel.CINCO, ScaleModel.PYXIS])
    def test_weight_decimals_follow_status_unit(self, model: ScaleModel) -> None:
        """Cinco and Pyxis take the decimal places from the unit of the last status."""
        core = started(model)
        weight = WeightReading(raw_value=1234, decimal_places=1, is_stable=True, is_negative=False)
        assert reports(core.receive(event_frame(weight), 10))[-1] == WeightEvent(
            WeightReading(1234, 2, is_stable=True, is_negative=False)
        )
        core.receive(status_frame(bytes((0x03, 0x5A, 0x05))), 20)
        (reported,) = [e for e in reports(core.receive(event_frame(weight), 30)) if e != Ready()]
        assert isinstance(reported, WeightEvent)
        assert reported.reading.decimal_places == 4
        assert str(reported.reading.value) == "0.1234"
        assert reported.reading.unit is WeightUnit.OUNCES

    @pytest.mark.parametrize("model", [ScaleModel.PEARL_S, ScaleModel.UMBRA, ScaleModel.ONYX])
    def test_other_models_keep_decimals(self, model: ScaleModel) -> None:
        """Other models keep the decimal places of the weight item."""
        core = started(model)
        core.receive(status_frame(bytes((0x05, 0x5A, 0x05, 0x00, 0x05))), 10)
        weight = WeightReading(raw_value=1234, decimal_places=1, is_stable=True, is_negative=False)
        assert reports(core.receive(event_frame(weight), 20))[-1] == WeightEvent(weight)


class TestTimer:
    """Section 5.5, 6.3, and 6.8: timer commands, reset residue, and timer messages."""

    def test_timer_commands_carry_a_counter(self) -> None:
        """The counter goes up by one with every timer command and wraps after 255."""
        core = started()
        assert core.timer_command(TimerAction.START) == TimerCommand(TimerAction.START, 0)
        assert core.timer_command(TimerAction.STOP) == TimerCommand(TimerAction.STOP, 1)
        for _ in range(253):
            core.timer_command(TimerAction.RESET)
        assert core.timer_command(TimerAction.START) == TimerCommand(TimerAction.START, 255)
        assert core.timer_command(TimerAction.START) == TimerCommand(TimerAction.START, 0)

    def test_tenths_left_after_reset_are_zero(self) -> None:
        """Pearl repeats 00 00 02 after a reset: it reads as zero until the timer moves."""
        core = started(ScaleModel.PEARL)
        core.advance(150)
        core.receive(event_frame(short_timer(0, 5, 3)), 100)
        core.timer_command(TimerAction.RESET)
        assert reports(core.receive(event_frame(short_timer(0, 5, 3)), 200)) == [
            TimerEvent(short_timer(0, 5, 3))
        ]
        for now in (300, 400):
            residue = reports(core.receive(event_frame(short_timer(0, 0, 2)), now))
            assert residue == [TimerEvent(short_timer(0, 0, 0))]
        assert reports(core.receive(event_frame(short_timer(0, 0, 3)), 500)) == [
            TimerEvent(short_timer(0, 0, 3))
        ]

    def test_timer_below_one_second_without_reset(self) -> None:
        """Without a reset, a timer below one second is reported as it is."""
        core = started(ScaleModel.PEARL)
        core.advance(150)
        events = reports(core.receive(event_frame(short_timer(0, 0, 2)), 100))
        assert events[-1] == TimerEvent(short_timer(0, 0, 2))

    def test_pyxis2_timer_message_sets_state(self) -> None:
        """A timer message gives the state to the timer items that follow."""
        core = started(ScaleModel.PYXIS_2)
        core.advance(150)
        core.receive(event_frame(short_timer(0, 1, 0)), 100)
        running = short_timer(0, 1, 0).with_state(TimerState.RUNNING)
        assert reports(core.receive(timer_message(0x00), 200)) == [TimerEvent(running)]
        assert reports(core.receive(event_frame(short_timer(0, 2, 0)), 300)) == [
            TimerEvent(short_timer(0, 2, 0).with_state(TimerState.RUNNING))
        ]
        stopped = reports(core.receive(timer_message(0x02), 400))
        assert stopped == [TimerEvent(short_timer(0, 2, 0).with_state(TimerState.STOPPED))]
        reset = reports(core.receive(timer_message(0x01), 500))
        assert reset == [TimerEvent(TimerReading(0, 0, 0, TimerState.READY))]

    def test_pyxis2_timer_message_before_timer_item(self) -> None:
        """A timer message before any timer item reports nothing but keeps the state."""
        core = started(ScaleModel.PYXIS_2)
        core.advance(150)
        assert reports(core.receive(timer_message(0x00), 100))[1:] == []
        assert reports(core.receive(event_frame(short_timer(0, 0, 5)), 200)) == [
            TimerEvent(short_timer(0, 0, 5).with_state(TimerState.RUNNING))
        ]

    def test_timer_command_makes_pyxis2_state_unknown(self) -> None:
        """After a timer command of the application, the state is unknown."""
        core = started(ScaleModel.PYXIS_2)
        core.advance(150)
        core.receive(timer_message(0x00), 100)
        core.timer_command(TimerAction.STOP)
        assert reports(core.receive(event_frame(short_timer(0, 3, 0)), 200)) == [
            TimerEvent(short_timer(0, 3, 0))
        ]

    def test_unknown_timer_action_is_ignored(self) -> None:
        """A timer message with an action this SDK does not know changes nothing."""
        core = started(ScaleModel.PYXIS_2)
        core.advance(150)
        core.receive(event_frame(short_timer(0, 1, 0)), 100)
        assert reports(core.receive(timer_message(0x07), 200)) == []

    @pytest.mark.parametrize(
        "model", [ScaleModel.PEARL, ScaleModel.LUNAR, ScaleModel.ONYX, ScaleModel.UMBRA]
    )
    def test_timer_message_ignored_on_other_models(self, model: ScaleModel) -> None:
        """Only Pyxis2 sends timer messages; others are ignored."""
        core = started(model)
        core.advance(150)
        core.receive(ONYX_EVENT, 100)
        assert reports(core.receive(timer_message(0x00), 200)) == []
