"""The simulated scale, alone and driven by a session core, in virtual time."""

from __future__ import annotations

from acaia_sdk import EventIntervals, TimerState
from acaia_sdk._protocol.command import (
    Command,
    Heartbeat,
    Identify,
    NotificationRequest,
    StatusRequest,
    Tare,
    TimerAction,
    TimerCommand,
)
from acaia_sdk._protocol.scale_model import ScaleModel
from acaia_sdk._session.core import (
    Lost,
    Ready,
    Report,
    Send,
    SessionCore,
    SessionEvent,
    StatusEvent,
    TimerEvent,
    WeightEvent,
)
from acaia_sdk._simulator.core import SimulatedScaleCore, command_for
from acaia_sdk._simulator.transport import FULL_LOAD, POUR_END, pour_load


class Simulation:
    """A session core and a simulated scale that talk to each other in virtual time."""

    def __init__(self) -> None:
        """Start the connection sequence at time 0."""
        self.now = 0
        self.scale = SimulatedScaleCore()
        self.session = SessionCore(ScaleModel.ONYX)
        self.events: list[SessionEvent] = []
        self.deliver(self.session.start(0))

    def deliver(self, effects: list[Send | Report]) -> None:
        """Write the commands to the scale and keep the events."""
        for effect in effects:
            if isinstance(effect, Send):
                self.scale.receive(effect.command.frame.data, self.now)
            else:
                self.events.append(effect.event)

    def run(self, duration: int, *, scale_answers: bool = True) -> None:
        """Advance both sides in 10 ms steps."""
        for _ in range(duration // 10):
            self.now += 10
            notifications = self.scale.advance(self.now)
            if scale_answers:
                for notification in notifications:
                    self.deliver(self.session.receive(notification, self.now))
            self.deliver(self.session.advance(self.now))

    def send(self, command: Command) -> None:
        """Write a command of the application."""
        self.scale.receive(command.frame.data, self.now)

    def of_type(self, kind: type[SessionEvent]) -> list[SessionEvent]:
        """The events of one type."""
        return [event for event in self.events if isinstance(event, kind)]


def test_connection_sequence_completes() -> None:
    """The simulated scale answers the identify command, and the session becomes ready."""
    simulation = Simulation()
    simulation.run(300)
    # The scale starts sending after the identify command, before the notification request.
    assert simulation.events.count(Ready()) == 1
    assert simulation.scale.received_commands[:2] == [
        Identify(),
        NotificationRequest.of(EventIntervals()),
    ]


def test_a_minute_of_data_without_loss() -> None:
    """Ten weights per second for a minute, a status every second, and no loss."""
    simulation = Simulation()
    simulation.run(60_000)
    assert Lost() not in simulation.events
    assert 590 <= len(simulation.of_type(WeightEvent)) <= 601
    assert 59 <= len(simulation.of_type(StatusEvent)) <= 61


def test_tare_and_timer_take_effect() -> None:
    """The weight returns to zero after tare, and the timer runs and stops."""
    simulation = Simulation()
    simulation.scale.set_load(500)
    simulation.run(500)
    simulation.send(Tare())
    simulation.send(TimerCommand(TimerAction.START, 0))
    simulation.run(1_000)
    simulation.send(TimerCommand(TimerAction.STOP, 1))
    simulation.run(500)
    last_weight = simulation.of_type(WeightEvent)[-1]
    last_timer = simulation.of_type(TimerEvent)[-1]
    assert isinstance(last_weight, WeightEvent)
    assert isinstance(last_timer, TimerEvent)
    assert last_weight.reading.raw_value == 0
    assert last_timer.reading.state is TimerState.STOPPED
    assert 9 <= last_timer.reading.elapsed_tenths <= 10


def test_status_request_is_answered_at_once() -> None:
    """A status request is answered at the next step."""
    simulation = Simulation()
    simulation.run(200)
    count = len(simulation.of_type(StatusEvent))
    simulation.send(StatusRequest())
    simulation.run(20)
    assert len(simulation.of_type(StatusEvent)) == count + 1


def test_silence_is_detected_after_5_seconds() -> None:
    """A scale that stops sending is lost 5 seconds after its last frame."""
    simulation = Simulation()
    simulation.run(1_000)
    simulation.run(5_000, scale_answers=False)
    assert simulation.events[-1] == Lost()


class TestSimulatedScaleCore:
    """The simulated scale on its own."""

    def test_silent_before_identify(self) -> None:
        """A scale that has not been identified sends nothing, even on a status request."""
        scale = SimulatedScaleCore()
        scale.receive(StatusRequest().frame.data, 0)
        assert scale.advance(1_000) == []

    def test_recognises_every_command(self) -> None:
        """Every command of the protocol is recognised, other writes are counted."""
        commands: list[Command] = [
            Heartbeat(),
            Identify(),
            Tare(),
            StatusRequest(),
            NotificationRequest(weight=3, battery=2, timer=5),
            TimerCommand(TimerAction.RESET, 42),
        ]
        for command in commands:
            assert command_for(command.frame.data) == command
        assert command_for(b"\xef\xdd\x7f") is None
        assert command_for(b"\x00" * 7) is None
        assert command_for(b"\x00" * 14) is None
        scale = SimulatedScaleCore()
        scale.receive(b"\x01\x02", 0)
        assert scale.unrecognised_write_count == 1

    def test_weight_interval_follows_the_request(self) -> None:
        """A weight interval of 0.5 s gives two event messages per second."""
        scale = SimulatedScaleCore()
        scale.receive(Identify().frame.data, 0)
        scale.receive(NotificationRequest(weight=5, battery=2, timer=5).frame.data, 0)
        scale.receive(NotificationRequest(weight=5, battery=2, timer=5).frame.data, 0)
        notifications = [n for now in range(10, 1_010, 10) for n in scale.advance(now)]
        events = [n for n in notifications if n[2] == 0x0C]
        assert len(events) == 2

    def test_negative_weight_after_tare_with_load_removed(self) -> None:
        """Removing the load after a tare gives a negative weight."""
        scale = SimulatedScaleCore()
        scale.receive(Identify().frame.data, 0)
        scale.set_load(100)
        scale.receive(Tare().frame.data, 0)
        scale.set_load(0)
        (event,) = [n for n in scale.advance(100) if n[2] == 0x0C]
        assert event[10] & 0x02

    def test_start_in_stopped_state_is_ignored(self) -> None:
        """Start in the stopped state is ignored; reset first."""
        scale = SimulatedScaleCore()
        scale.receive(Identify().frame.data, 0)
        scale.receive(TimerCommand(TimerAction.START).frame.data, 0)
        scale.receive(TimerCommand(TimerAction.STOP, 1).frame.data, 2_000)
        scale.receive(TimerCommand(TimerAction.START, 2).frame.data, 3_000)
        (event,) = [n for n in scale.advance(3_100) if n[2] == 0x0C][-1:]
        assert event[12:16] == bytes((0, 2, 0, 2))

    def test_pour_cycle(self) -> None:
        """The load is empty, rises, holds, and returns to zero."""
        assert pour_load(-5) == 0
        assert pour_load(1_000) == 0
        assert pour_load(7_000) == FULL_LOAD // 2
        assert pour_load(POUR_END) == FULL_LOAD
        assert pour_load(20_000) == 0
