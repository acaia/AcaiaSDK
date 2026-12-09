"""The protocol logic of one connection, without any input or output of its own.

The owner tells the session what happened and when: the link opened, bytes arrived, time passed.
The session answers with effects: commands to send and events to report. Because time is a
parameter, tests run the whole connection sequence without waiting. Nothing here uses asyncio.
"""

from __future__ import annotations

from dataclasses import dataclass
from enum import Enum

from acaia_sdk._protocol.command import (
    COUNTER_MODULUS,
    Command,
    Heartbeat,
    Identify,
    NotificationRequest,
    TimerAction,
    TimerCommand,
)
from acaia_sdk._protocol.event_message import (
    TIMER_ZERO,
    BatteryReading,
    EventItem,
    TimerReading,
    WeightReading,
    event_items,
)
from acaia_sdk._protocol.frame import Frame, MessageType
from acaia_sdk._protocol.frame_assembler import AssemblerOutput, FrameAssembler, FrameFailure
from acaia_sdk._protocol.scale_model import ScaleModel
from acaia_sdk._protocol.status_message import StatusReading, status_reading
from acaia_sdk.models import EventIntervals, TimerState, WeightUnit


@dataclass(frozen=True)
class SessionTiming:
    """The time constants of a session, in milliseconds. See section 4 of the protocol."""

    heartbeat_interval: int = 2_000
    """The time between two heartbeat commands."""

    notification_request_delay: int = 150
    """The time between the identify command and the notification request command."""

    liveness_timeout: int = 5_000
    """The time without a valid frame after which the connection counts as lost."""

    identify_retry_interval: int = 1_000
    """The time after an identify command at which it is sent again, when the scale is silent."""


@dataclass(frozen=True)
class Ready:
    """The connection sequence is complete and the scale is sending data."""


@dataclass(frozen=True)
class WeightEvent:
    """The scale reported a weight."""

    reading: WeightReading
    """The weight."""


@dataclass(frozen=True)
class TimerEvent:
    """The scale reported its timer."""

    reading: TimerReading
    """The timer."""


@dataclass(frozen=True)
class BatteryEvent:
    """The scale reported its battery level."""

    percent: int
    """The battery level as a percentage."""


@dataclass(frozen=True)
class StatusEvent:
    """The scale sent a status message."""

    reading: StatusReading
    """The status."""


@dataclass(frozen=True)
class FrameRejected:
    """A frame was received and rejected."""

    failure: FrameFailure
    """Why it was rejected."""


@dataclass(frozen=True)
class Lost:
    """No valid frame arrived within the liveness timeout. The session is over."""


#: Something a session reports to its owner.
SessionEvent = Ready | WeightEvent | TimerEvent | BatteryEvent | StatusEvent | FrameRejected | Lost


@dataclass(frozen=True)
class Send:
    """Write this command to the scale."""

    command: Command
    """The command."""


@dataclass(frozen=True)
class Report:
    """Report this event."""

    event: SessionEvent
    """The event."""


#: Something the owner of a session must do.
Effect = Send | Report


class _Phase(Enum):
    """The stage of the session."""

    IDLE = "idle"
    ACTIVE = "active"
    CLOSED = "closed"


#: The timer state a timer message announces, by its action byte (section 6.8).
_TIMER_MESSAGE_STATES: dict[int, TimerState] = {
    TimerAction.START: TimerState.RUNNING,
    TimerAction.RESET: TimerState.READY,
    TimerAction.STOP: TimerState.STOPPED,
}


class SessionCore:
    """The protocol logic of one connection.

    The core is a state machine: each call changes its state and returns the effects the owner
    must carry out. It does no input or output and never reads the time itself.
    """

    def __init__(
        self,
        model: ScaleModel,
        *,
        sends_heartbeat: bool = False,
        timing: SessionTiming | None = None,
        intervals: EventIntervals | None = None,
    ) -> None:
        """Create a session for one connection.

        Args:
            model: The model of the connected scale.
            sends_heartbeat: Whether to send the heartbeat command (section 5.1).
            timing: The time constants. Tests pass shorter ones.
            intervals: How often the scale is asked to report.
        """
        self._model = model
        self._sends_heartbeat = sends_heartbeat
        self._timing = timing or SessionTiming()
        self._notification_request = NotificationRequest.of(intervals or EventIntervals())
        self._phase = _Phase.IDLE
        self._assembler = FrameAssembler()
        self._timer_counter = 0
        self._timer_state: TimerState | None = None
        self._last_timer: TimerReading | None = None
        self._status_unit = WeightUnit.GRAMS
        self._notification_request_deadline: int | None = None
        self._identify_retry_deadline: int | None = None
        self._heartbeat_deadline: int | None = None
        self._awaits_reset_reading = False
        self._reset_residue: TimerReading | None = None
        self._last_frame_time = 0
        self._has_seen_frame = False
        self._is_ready = False

    @property
    def next_deadline(self) -> int | None:
        """The next time ``advance`` has work to do, or ``None`` when the session is not active."""
        if self._phase is not _Phase.ACTIVE:
            return None
        deadlines = [
            self._notification_request_deadline,
            self._identify_retry_deadline,
            self._heartbeat_deadline,
            self._last_frame_time + self._timing.liveness_timeout,
        ]
        return min(deadline for deadline in deadlines if deadline is not None)

    def start(self, now: int) -> list[Effect]:
        """Begin the connection sequence. Call once, when the link is open and notifying.

        Args:
            now: The current time.

        Returns:
            The identify command, after the first heartbeat when the scale needs one.
        """
        if self._phase is not _Phase.IDLE:
            return []
        self._phase = _Phase.ACTIVE
        self._last_frame_time = now
        commands: list[Command] = []
        if self._sends_heartbeat:
            self._heartbeat_deadline = now + self._timing.heartbeat_interval
            commands.append(Heartbeat())
        commands.extend(self._identify(now))
        return [Send(command) for command in commands]

    def receive(self, data: bytes, now: int) -> list[Effect]:
        """Process bytes from the scale.

        Args:
            data: The value of one notification.
            now: The current time.

        Returns:
            The events decoded from the frames that are now complete.
        """
        if self._phase is not _Phase.ACTIVE:
            return []
        self._assembler, outputs = self._assembler.feed(data)
        events: list[SessionEvent] = []
        for output in outputs:
            events.extend(self._events_for(output))
        if any(isinstance(output, Frame) for output in outputs):
            self._last_frame_time = now
            self._has_seen_frame = True
            # The scale has taken the identify command.
            self._identify_retry_deadline = None
        return [Report(event) for event in self._ready_event_if_due() + events]

    def advance(self, now: int) -> list[Effect]:
        """Do the work that is due at ``now``.

        That is the identify retry, the notification request, heartbeats when the scale needs
        them, and the liveness check.

        Args:
            now: The current time.

        Returns:
            The commands to send, or ``Lost`` when the scale has gone silent.
        """
        if self._phase is not _Phase.ACTIVE:
            return []
        if now - self._last_frame_time >= self._timing.liveness_timeout:
            self._phase = _Phase.CLOSED
            return [Report(Lost())]
        commands = (
            self._identify_retry_if_due(now)
            + self._notification_request_if_due(now)
            + self._heartbeat_if_due(now)
        )
        effects: list[Effect] = [Send(command) for command in commands]
        return effects + [Report(event) for event in self._ready_event_if_due()]

    def timer_command(self, action: TimerAction) -> TimerCommand:
        """Build the next timer command. Each one carries the next value of the counter.

        A model that sends timer messages reports only the changes made on the scale itself, so
        its timer state is unknown from here until its next timer message.

        Args:
            action: What the timer is to do.

        Returns:
            The command to send.
        """
        command = TimerCommand(action, self._timer_counter)
        self._timer_counter = (self._timer_counter + 1) % COUNTER_MODULUS
        self._timer_state = None
        self._awaits_reset_reading = self._awaits_reset_reading or action is TimerAction.RESET
        return command

    def close(self) -> None:
        """End the session. Later calls produce no effects."""
        self._phase = _Phase.CLOSED

    def _identify_retry_if_due(self, now: int) -> list[Command]:
        """Send the identify command again when the scale has not answered the last one.

        A scale that was not ready for the first one would otherwise stay silent.
        """
        deadline = self._identify_retry_deadline
        if deadline is None or now < deadline:
            return []
        return self._identify(now)

    def _identify(self, now: int) -> list[Command]:
        """Send the identify command, and schedule the notification request and the next try."""
        self._notification_request_deadline = now + self._timing.notification_request_delay
        self._identify_retry_deadline = now + self._timing.identify_retry_interval
        return [Identify()]

    def _notification_request_if_due(self, now: int) -> list[Command]:
        """Send the notification request once its delay has passed."""
        deadline = self._notification_request_deadline
        if deadline is None or now < deadline:
            return []
        self._notification_request_deadline = None
        return [self._notification_request]

    def _heartbeat_if_due(self, now: int) -> list[Command]:
        """Send a heartbeat when one is due. A late heartbeat is not followed by a burst."""
        deadline = self._heartbeat_deadline
        if deadline is None or now < deadline:
            return []
        self._heartbeat_deadline = now + self._timing.heartbeat_interval
        return [Heartbeat()]

    def _ready_event_if_due(self) -> list[SessionEvent]:
        """Report ``Ready`` once: when the notification request was sent and a frame arrived."""
        if self._is_ready or self._notification_request_deadline is not None:
            return []
        if not self._has_seen_frame:
            return []
        self._is_ready = True
        return [Ready()]

    def _events_for(self, output: AssemblerOutput) -> list[SessionEvent]:
        """Decode one output of the frame assembler, and keep the unit of a status message."""
        if isinstance(output, FrameFailure):
            return [FrameRejected(output)]
        if output.type == MessageType.EVENT:
            items = event_items(output.payload, self._model.timer_item_length)
            return [self._event_for(item) for item in items]
        if output.type == MessageType.TIMER:
            return self._timer_events_for_message(output.payload)
        if output.type == MessageType.STATUS:
            reading = status_reading(output.payload, self._model.status_unit_index)
            if reading is None:
                return []
            self._status_unit = reading.unit or self._status_unit
            return [BatteryEvent(reading.battery_percent), StatusEvent(reading)]
        return []

    def _event_for(self, item: EventItem) -> SessionEvent:
        """Convert one item of an event message.

        On the models that need it, the weight takes its decimal places from the unit of the
        last status message. A timer item without a state byte takes the state of the last
        timer message.
        """
        if isinstance(item, WeightReading):
            if self._model.reads_decimal_places_from_status:
                return WeightEvent(item.with_decimal_places_for(self._status_unit))
            return WeightEvent(item)
        if isinstance(item, BatteryReading):
            return BatteryEvent(item.percent)
        reading = self._without_reset_residue(item)
        if self._model.sends_timer_messages and reading.state is None:
            reading = reading.with_state(self._timer_state)
        self._last_timer = reading
        return TimerEvent(reading)

    def _without_reset_residue(self, reading: TimerReading) -> TimerReading:
        """Report the timer as zero after a reset, while the scale repeats the same item.

        This applies to an item with zero minutes and zero seconds. On some models its tenths
        are not zero: Pearl sends ``00 00 02`` after every reset, which would read 0.2 seconds.
        """
        if self._awaits_reset_reading and reading.minutes == 0 and reading.seconds == 0:
            self._awaits_reset_reading = False
            self._reset_residue = reading
        if reading != self._reset_residue:
            # The timer shows another value: the command has not taken effect yet, or the
            # timer is counting again.
            self._reset_residue = None
            return reading
        return TimerReading(minutes=0, seconds=0, tenths=0, state=reading.state)

    def _timer_events_for_message(self, payload: bytes) -> list[SessionEvent]:
        """Apply a timer message: the timer changed on the scale itself (section 6.8).

        Args:
            payload: The payload of the message: a byte to ignore, then the action.

        Returns:
            The last timer reading with its new state, or nothing when no reading has arrived
            yet, the model sends no timer messages, or the action is not known.
        """
        state = _TIMER_MESSAGE_STATES.get(payload[-1]) if payload else None
        if not self._model.sends_timer_messages or state is None:
            return []
        self._timer_state = state
        if state is TimerState.READY:
            self._last_timer = TIMER_ZERO
        if self._last_timer is None:
            return []
        self._last_timer = self._last_timer.with_state(state)
        return [TimerEvent(self._last_timer)]
