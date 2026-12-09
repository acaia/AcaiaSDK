"""The behaviour of a simulated Onyx, without any input or output of its own.

The owner passes in the commands the application writes and the current time. The simulator
answers with the notifications a scale would send. It follows the Acaia Open Protocol: it starts
sending after the identify command, sends a weight and a timer item every 100 ms, sends its
battery level in a status message every second, and answers a status request at once.
"""

from __future__ import annotations

from dataclasses import dataclass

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
from acaia_sdk._protocol.event_message import (
    EventItem,
    TimerReading,
    WeightReading,
    event_payload,
)
from acaia_sdk._protocol.frame import PREFIX_LENGTH, Frame, MessageType
from acaia_sdk._protocol.status_message import status_payload
from acaia_sdk.models import TimerState

#: The time between two event messages, in milliseconds.
EVENT_INTERVAL = 100

#: The time between two status messages, in milliseconds.
STATUS_INTERVAL = 1_000

#: The longest period for which missed event messages are sent late. Older ones are skipped.
MAX_CATCH_UP = 1_000

#: The number of decimal places of the simulated weight, which is in grams.
DECIMAL_PLACES = 1

#: The battery level a simulated scale reports unless told otherwise.
DEFAULT_BATTERY_PERCENT = 87

#: The length of one timer step, and of one unit of the weight interval, in milliseconds.
_TENTH = 100

#: The commands without parameters that the simulator recognises.
_FIXED_COMMANDS: tuple[Command, ...] = (Heartbeat(), Identify(), Tare(), StatusRequest())

#: The index in a frame of the counter of a timer command.
_COUNTER_INDEX = PREFIX_LENGTH

#: The indices in a frame of the weight, battery, and timer intervals of a notification request.
_WEIGHT_INTERVAL_INDEX = PREFIX_LENGTH + 2
_BATTERY_INTERVAL_INDEX = PREFIX_LENGTH + 4
_TIMER_INTERVAL_INDEX = PREFIX_LENGTH + 6

#: The largest value of one byte.
_BYTE_MAX = 0xFF


@dataclass(frozen=True)
class _Ready:
    """The timer is at zero and not counting."""


@dataclass(frozen=True)
class _Running:
    """The timer is counting."""

    since: int
    """When it started."""


@dataclass(frozen=True)
class _Stopped:
    """The timer is not counting and holds a value."""

    elapsed: int
    """The elapsed time it holds, in milliseconds."""


_TimerPhase = _Ready | _Running | _Stopped


def command_for(data: bytes) -> Command | None:
    """The command that a write holds, or ``None`` when it is not one whole command frame."""
    for command in _FIXED_COMMANDS:
        if command.frame.data == data:
            return command
    if len(data) > _TIMER_INTERVAL_INDEX:
        request = NotificationRequest(
            weight=data[_WEIGHT_INTERVAL_INDEX],
            battery=data[_BATTERY_INTERVAL_INDEX],
            timer=data[_TIMER_INTERVAL_INDEX],
        )
        return request if request.frame.data == data else None
    if len(data) > _COUNTER_INDEX:
        timers = (TimerCommand(action, data[_COUNTER_INDEX]) for action in TimerAction)
        return next((timer for timer in timers if timer.frame.data == data), None)
    return None


def _next_timer(phase: _TimerPhase, action: TimerAction, now: int) -> _TimerPhase:
    """The timer state after a timer command. See section 5.5 of the protocol."""
    if action is TimerAction.RESET:
        return _Ready()
    if action is TimerAction.START and isinstance(phase, _Ready):
        return _Running(since=now)
    if action is TimerAction.STOP and isinstance(phase, _Running):
        return _Stopped(elapsed=now - phase.since)
    return phase


class SimulatedScaleCore:
    """The behaviour of a simulated Onyx. Times are in milliseconds."""

    def __init__(self, battery_percent: int = DEFAULT_BATTERY_PERCENT) -> None:
        """Create a simulated scale with an empty platform.

        Args:
            battery_percent: The battery level to report.
        """
        self.battery_percent = battery_percent
        self.received_commands: list[Command] = []
        self.unrecognised_write_count = 0
        self._event_interval = EVENT_INTERVAL
        self._load = 0
        self._tare_offset = 0
        self._previous_net: int | None = None
        self._timer: _TimerPhase = _Ready()
        self._next_event: int | None = None
        self._next_status: int | None = None

    def set_load(self, tenths_of_gram: int) -> None:
        """Put a load on the platform, in tenths of a gram."""
        self._load = tenths_of_gram

    def receive(self, data: bytes, now: int) -> None:
        """Process one write from the application.

        Args:
            data: The bytes of the write. A command is recognised only as one whole frame.
            now: The current time.
        """
        command = command_for(data)
        if command is None:
            self.unrecognised_write_count += 1
            return
        self.received_commands.append(command)
        if isinstance(command, NotificationRequest):
            # Like Onyx, the simulated scale sends the timer with every weight, and the
            # battery level in the status message.
            self._set_event_interval(command.weight, now)
        elif isinstance(command, Identify) and self._next_event is None:
            self._next_event = now + self._event_interval
            self._next_status = now + EVENT_INTERVAL
        elif isinstance(command, Tare):
            self._tare_offset = self._load
        elif isinstance(command, TimerCommand):
            self._timer = _next_timer(self._timer, command.action, now)
        elif isinstance(command, StatusRequest) and self._next_status is not None:
            # Before the identify command the scale stays silent.
            self._next_status = now

    def _set_event_interval(self, tenths: int, now: int) -> None:
        """Change the time between two event messages.

        When the interval is a new one and the scale has started sending, the next message
        follows a whole interval later.
        """
        interval = max(tenths, 1) * _TENTH
        if interval == self._event_interval:
            return
        self._event_interval = interval
        if self._next_event is not None:
            self._next_event = now + interval

    def advance(self, now: int) -> list[bytes]:
        """Produce the notifications that are due at ``now``, each holding one frame."""
        first_event, first_status = self._next_event, self._next_status
        if first_event is None or first_status is None:
            return []
        start = max(first_event, now - MAX_CATCH_UP)
        times = list(range(start, now + 1, self._event_interval)) if start <= now else []
        notifications = [self._event_notification(time) for time in times]
        last = times[-1] if times else first_event - self._event_interval
        self._next_event = last + self._event_interval
        if first_status <= now:
            self._next_status = now + STATUS_INTERVAL
            status = Frame(MessageType.STATUS, status_payload(self.battery_percent))
            notifications.append(status.data)
        return notifications

    def _event_notification(self, time: int) -> bytes:
        """Build the event message for one point in time."""
        net = self._load - self._tare_offset
        weight = WeightReading(
            raw_value=min(abs(net), 0xFFFFFFFF),
            decimal_places=DECIMAL_PLACES,
            is_stable=self._previous_net is None or self._previous_net == net,
            is_negative=net < 0,
        )
        self._previous_net = net
        items: list[EventItem] = [weight, self._timer_reading(time)]
        return Frame(MessageType.EVENT, event_payload(items)).data

    def _timer_reading(self, time: int) -> TimerReading:
        """The timer item for one point in time."""
        if isinstance(self._timer, _Running):
            elapsed, state = max(time - self._timer.since, 0), TimerState.RUNNING
        elif isinstance(self._timer, _Stopped):
            elapsed, state = self._timer.elapsed, TimerState.STOPPED
        else:
            elapsed, state = 0, TimerState.READY
        steps = elapsed // _TENTH
        seconds = steps // 10
        return TimerReading(
            minutes=min(seconds // 60, _BYTE_MAX),
            seconds=seconds % 60,
            tenths=steps % 10,
            state=state,
        )
