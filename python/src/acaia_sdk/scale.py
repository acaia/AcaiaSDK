"""A connected Acaia scale."""

from __future__ import annotations

import asyncio
import logging
from enum import Enum
from types import TracebackType

from acaia_sdk._protocol.command import (
    Command,
    NotificationRequest,
    StatusRequest,
    Tare,
    TimerAction,
    TimerCommand,
)
from acaia_sdk._protocol.event_message import TimerReading, WeightReading
from acaia_sdk._protocol.scale_model import needs_heartbeat
from acaia_sdk._protocol.status_message import StatusReading
from acaia_sdk._session.clock import SessionClock
from acaia_sdk._session.core import (
    BatteryEvent,
    Effect,
    FrameRejected,
    Lost,
    Ready,
    Send,
    SessionCore,
    SessionEvent,
    SessionTiming,
    StatusEvent,
    TimerEvent,
    WeightEvent,
)
from acaia_sdk._support.broadcaster import BUFFER_SIZE, Broadcaster, UpdateStream
from acaia_sdk._transport.base import ScaleLink
from acaia_sdk.errors import AcaiaError, AcaiaErrorKind
from acaia_sdk.models import (
    ConnectionState,
    DisconnectReason,
    DiscoveredScale,
    EventIntervals,
    PacketDirection,
    RawPacket,
    ScaleStatus,
    ScaleTimer,
    Weight,
)

_log = logging.getLogger("acaia_sdk.session")

#: The highest battery level, in percent.
_FULL_BATTERY = 100

#: The number of timer steps in one second.
_TENTHS_PER_SECOND = 10


class _Phase(Enum):
    """The stage of the connection."""

    IDLE = "idle"
    CONNECTING = "connecting"
    CONNECTED = "connected"
    DISCONNECTED = "disconnected"


class AcaiaScale:
    """A connected Acaia scale.

    Get one from ``AcaiaCentral.connect()``. Read the weight, the timer, the battery level, and
    the status from the update streams, and send the tare and timer commands with the methods.

    Every update stream first yields the latest value, then each later one, and ends when the
    connection ends. A stream opened after the connection ended yields the last value and ends.

    A scale does not reconnect: after a disconnection, connect again. Call ``disconnect()``, or
    use the scale with ``async with``, when it is no longer needed. All methods must be called
    on the event loop that connected the scale.
    """

    #: The shortest time between two timer commands, in milliseconds. A scale can miss a timer
    #: command that directly follows another one. See section 5.5 of the Acaia Open Protocol.
    TIMER_COMMAND_SPACING = 250

    #: The step of the session's clock, in milliseconds. The clock drops the fraction of each
    #: time, so two times that it gives 250 ms apart can be almost one step closer. The wait
    #: between two timer commands is one step longer for that reason.
    _CLOCK_STEP = 1

    def __init__(
        self,
        scale: DiscoveredScale,
        link: ScaleLink,
        *,
        timing: SessionTiming,
        clock: SessionClock,
        intervals: EventIntervals,
    ) -> None:
        """Create a scale for an open link. ``AcaiaCentral.connect()`` creates and starts it."""
        self._id = scale.id
        self._name = scale.name
        self._has_timer = scale.has_timer
        self._link = link
        self._clock = clock
        self._core = SessionCore(
            scale._model,
            sends_heartbeat=needs_heartbeat(scale.name),
            timing=timing,
            intervals=intervals,
        )
        self._outbox: asyncio.Queue[Command] = asyncio.Queue()
        self._weights: Broadcaster[Weight] = Broadcaster()
        self._timers: Broadcaster[ScaleTimer] = Broadcaster()
        self._batteries: Broadcaster[int] = Broadcaster()
        self._statuses: Broadcaster[ScaleStatus] = Broadcaster()
        self._states: Broadcaster[ConnectionState] = Broadcaster()
        self._packets: Broadcaster[RawPacket] = Broadcaster(replay=BUFFER_SIZE)
        self._phase = _Phase.IDLE
        self._tasks: list[asyncio.Task[None]] = []
        self._timekeeper: asyncio.Task[None] | None = None
        self._ready: asyncio.Future[None] | None = None
        self._close_task: asyncio.Task[None] | None = None
        self._last_battery: int | None = None
        self._last_timer_command: int | None = None

    # Reading

    @property
    def id(self) -> str:
        """The identifier of the scale, equal to ``DiscoveredScale.id``."""
        return self._id

    @property
    def name(self) -> str:
        """The Bluetooth name of the scale."""
        return self._name

    @property
    def has_timer(self) -> bool:
        """Whether the scale has a timer. On a scale without one, the timer methods do nothing."""
        return self._has_timer

    @property
    def is_connected(self) -> bool:
        """Whether the scale is connected."""
        return self._phase is _Phase.CONNECTED

    def weight_updates(self) -> UpdateStream[Weight]:
        """The weight, each time the scale reports it. Onyx reports about ten times per second."""
        return self._weights.stream()

    def timer_updates(self) -> UpdateStream[ScaleTimer]:
        """The timer, each time the scale reports it. See ``ScaleTimer.state``."""
        return self._timers.stream()

    def battery_updates(self) -> UpdateStream[int]:
        """The battery level in percent, 0 to 100, each time it changes."""
        return self._batteries.stream()

    def status_updates(self) -> UpdateStream[ScaleStatus]:
        """The status, each time the scale reports it.

        Onyx reports it about once per second. To get the status from a scale that reports it
        less often, call ``request_status()``.
        """
        return self._statuses.stream()

    def connection_states(self) -> UpdateStream[ConnectionState]:
        """The connection state, each time it changes."""
        return self._states.stream()

    def raw_packets(self) -> UpdateStream[RawPacket]:
        """The raw bytes of every write to the scale and every notification from it.

        For diagnostics and for learning the protocol. The stream starts with the 64 most recent
        packets, which right after connecting include the connection sequence. The SDK has no
        way to send bytes of your own: packets are for reading only.
        """
        return self._packets.stream()

    # Commands

    async def tare(self) -> None:
        """Set the current weight as zero. The weight updates show the result.

        The method returns once the command is queued, not when the scale has applied it: the
        update streams show when it has taken effect. A command queued immediately before
        ``disconnect()``, or before leaving ``async with``, may not be written.

        Raises:
            AcaiaError: ``NOT_CONNECTED`` when the scale is not connected.
        """
        self._send(Tare())

    async def start_timer(self) -> None:
        """Start the timer.

        On Onyx and Pyxis2, the timer starts only from the ready state. To restart a stopped
        timer, call ``reset_timer()`` first, and then this method.

        The scale can miss a timer command that directly follows another one, so the SDK writes
        each timer command at least 250 ms after the previous one. On a scale without a timer,
        such as Umbra (see ``has_timer``), the timer methods do nothing.

        The method returns once the command is queued, not when the scale has applied it: the
        update streams show when it has taken effect. A command queued immediately before
        ``disconnect()``, or before leaving ``async with``, may not be written.

        Raises:
            AcaiaError: ``NOT_CONNECTED`` when the scale is not connected.
        """
        self._send_timer(TimerAction.START)

    async def stop_timer(self) -> None:
        """Stop the timer. The timer keeps its value.

        The method returns once the command is queued, not when the scale has applied it: the
        update streams show when it has taken effect. A command queued immediately before
        ``disconnect()``, or before leaving ``async with``, may not be written.

        Raises:
            AcaiaError: ``NOT_CONNECTED`` when the scale is not connected.
        """
        self._send_timer(TimerAction.STOP)

    async def reset_timer(self) -> None:
        """Return the timer to zero and to the ready state.

        The method returns once the command is queued, not when the scale has applied it: the
        update streams show when it has taken effect. A command queued immediately before
        ``disconnect()``, or before leaving ``async with``, may not be written.

        Raises:
            AcaiaError: ``NOT_CONNECTED`` when the scale is not connected.
        """
        self._send_timer(TimerAction.RESET)

    async def set_event_intervals(self, intervals: EventIntervals) -> None:
        """Set how often the scale reports the weight, the timer, and the battery level.

        A new connection starts with the intervals given to ``AcaiaCentral.connect()``. The
        scale does not confirm the command: the rates of the updates show the result.

        Args:
            intervals: The intervals to ask for.

        The method returns once the command is queued, not when the scale has applied it: the
        update streams show when it has taken effect. A command queued immediately before
        ``disconnect()``, or before leaving ``async with``, may not be written.

        Raises:
            AcaiaError: ``NOT_CONNECTED`` when the scale is not connected.
        """
        self._send(NotificationRequest.of(intervals))

    async def request_status(self) -> None:
        """Ask the scale for its status, which ``status_updates()`` delivers.

        The method returns once the command is queued, not when the scale has applied it: the
        update streams show when it has taken effect. A command queued immediately before
        ``disconnect()``, or before leaving ``async with``, may not be written.

        Raises:
            AcaiaError: ``NOT_CONNECTED`` when the scale is not connected.
        """
        self._send(StatusRequest())

    async def disconnect(self) -> None:
        """End the connection. Disconnecting a disconnected scale does nothing.

        Commands that are still queued are dropped, not written: a command sent immediately
        before this call may not reach the scale. To make sure a command has taken effect
        before disconnecting, wait for the update that shows it, such as a weight near zero
        after ``tare()``. Returns once the link is closed.
        """
        await self._end(DisconnectReason.REQUESTED)

    async def __aenter__(self) -> AcaiaScale:
        """Return this scale."""
        return self

    async def __aexit__(
        self,
        exc_type: type[BaseException] | None,
        exc: BaseException | None,
        traceback: TracebackType | None,
    ) -> None:
        """Disconnect."""
        await self.disconnect()

    # Lifecycle

    async def _start(self) -> None:
        """Run the connection sequence and return when the scale is sending data.

        Raises:
            AcaiaError: ``CONNECTION_LOST`` when the scale does not answer.
            asyncio.CancelledError: When the task is cancelled. The link is closed first.
        """
        if self._phase is not _Phase.IDLE:
            raise AcaiaError(AcaiaErrorKind.CONNECTION_FAILED)
        self._phase = _Phase.CONNECTING
        _log.info("starting session with %s", self._name)
        loop = asyncio.get_running_loop()
        self._ready = loop.create_future()
        self._apply(self._core.start(self._clock.now()))
        self._tasks = [
            loop.create_task(self._read()),
            loop.create_task(self._write_commands()),
        ]
        self._launch_timekeeper()
        try:
            await self._ready
        except BaseException:
            # The attempt failed or was cancelled. Return only once the link is closed.
            await self._end(DisconnectReason.REQUESTED)
            raise

    def _launch_timekeeper(self) -> None:
        """Start the task that keeps time, replacing the one that is running."""
        if self._timekeeper is not None:
            self._timekeeper.cancel()
        self._timekeeper = asyncio.get_running_loop().create_task(self._keep_time())

    async def _keep_time(self) -> None:
        """Let the session do its work at each of its deadlines."""
        while (deadline := self._core.next_deadline) is not None:
            await self._clock.sleep_until(deadline)
            self._apply(self._core.advance(self._clock.now()))

    async def _read(self) -> None:
        """Pass the bytes the scale sends to the session, until the link closes."""
        async for data in self._link.incoming():
            self._receive(data)
        self._tear_down(DisconnectReason.CONNECTION_LOST)

    async def _write_commands(self) -> None:
        """Write the queued commands in order, spacing the timer commands."""
        while True:
            command = await self._outbox.get()
            await self._pace(command)
            data = command.frame.data
            try:
                await self._link.write(data)
            except Exception:  # noqa: BLE001 - any failed write ends the connection, logged in full.
                _log.exception("writing %r to %s failed", command, self._name)
                self._tear_down(DisconnectReason.CONNECTION_LOST)
                return
            if isinstance(command, TimerCommand):
                # The spacing counts from the end of the write, so that a write delayed after
                # its wait cannot bring the next command closer.
                self._last_timer_command = self._clock.now()
            self._packets.send(RawPacket(PacketDirection.SENT, data))

    async def _pace(self, command: Command) -> None:
        """Wait until a timer command can be written. Other commands do not wait."""
        if isinstance(command, TimerCommand) and self._last_timer_command is not None:
            spacing = self.TIMER_COMMAND_SPACING + self._CLOCK_STEP
            await self._clock.sleep_until(self._last_timer_command + spacing)

    async def _end(self, reason: DisconnectReason) -> None:
        """End the connection and return when the link is closed, also for a later caller."""
        self._tear_down(reason)
        if self._close_task is not None:
            await asyncio.shield(self._close_task)

    def _tear_down(self, reason: DisconnectReason) -> None:
        """Stop the session, tell every subscriber, and start closing the link."""
        if self._phase is _Phase.DISCONNECTED:
            return
        self._phase = _Phase.DISCONNECTED
        _log.info("session with %s ended: %s", self._name, reason.value)
        self._core.close()
        current = asyncio.current_task()
        for task in [*self._tasks, self._timekeeper]:
            if task is not None and task is not current:
                task.cancel()
        self._states.send(ConnectionState.disconnected(reason))
        self._finish_streams()
        self._fail_ready(reason)
        self._close_task = asyncio.get_running_loop().create_task(self._link.close())

    def _finish_streams(self) -> None:
        """End every update stream."""
        finishers = (
            self._weights.finish,
            self._timers.finish,
            self._batteries.finish,
            self._statuses.finish,
            self._states.finish,
            self._packets.finish,
        )
        for finish in finishers:
            finish()

    def _fail_ready(self, reason: DisconnectReason) -> None:
        """End a connection sequence that is still running."""
        if self._ready is None or self._ready.done():
            return
        if reason is DisconnectReason.REQUESTED:
            self._ready.cancel()
        else:
            self._ready.set_exception(AcaiaError(AcaiaErrorKind.CONNECTION_LOST))

    # Session

    def _send(self, command: Command) -> None:
        """Queue a command from the application."""
        if self._phase is not _Phase.CONNECTED:
            raise AcaiaError(AcaiaErrorKind.NOT_CONNECTED)
        _log.info("sending %r to %s", command, self._name)
        self._outbox.put_nowait(command)

    def _send_timer(self, action: TimerAction) -> None:
        """Queue a timer command, unless the scale has no timer."""
        if self._phase is not _Phase.CONNECTED:
            raise AcaiaError(AcaiaErrorKind.NOT_CONNECTED)
        if not self._has_timer:
            _log.info(
                "%s has no timer, so the timer command %s is not sent", self._name, action.name
            )
            return
        self._send(self._core.timer_command(action))

    def _receive(self, data: bytes) -> None:
        """Pass received bytes to the session."""
        self._packets.send(RawPacket(PacketDirection.RECEIVED, data))
        deadline = self._core.next_deadline
        effects = self._core.receive(data, self._clock.now())
        # A received frame only moves the deadlines later today. Should one ever bring the next
        # deadline forward, the timekeeper, asleep until the old one, starts again.
        following = self._core.next_deadline
        if deadline is not None and following is not None and following < deadline:
            self._launch_timekeeper()
        self._apply(effects)

    def _apply(self, effects: list[Effect]) -> None:
        """Carry out what the session asks for."""
        for effect in effects:
            if isinstance(effect, Send):
                self._outbox.put_nowait(effect.command)
            else:
                self._handle(effect.event)

    def _handle(self, event: SessionEvent) -> None:
        """Publish one event of the session."""
        if isinstance(event, Ready):
            self._become_connected()
        elif isinstance(event, WeightEvent):
            self._weights.send(weight_from(event.reading))
        elif isinstance(event, TimerEvent):
            self._timers.send(timer_from(event.reading))
        elif isinstance(event, BatteryEvent):
            self._publish_battery(event.percent)
        elif isinstance(event, StatusEvent):
            self._statuses.send(status_from(event.reading))
        elif isinstance(event, FrameRejected):
            _log.error("rejected a frame from %s: %s", self._name, event.failure.value)
        elif isinstance(event, Lost):
            _log.error("%s stopped sending data", self._name)
            self._tear_down(DisconnectReason.CONNECTION_LOST)

    def _become_connected(self) -> None:
        """Mark the connection sequence as complete."""
        if self._phase is not _Phase.CONNECTING:
            return
        self._phase = _Phase.CONNECTED
        _log.info("%s is connected", self._name)
        self._states.send(ConnectionState.connected())
        if self._ready is not None and not self._ready.done():
            self._ready.set_result(None)

    def _publish_battery(self, percent: int) -> None:
        """Publish the battery level when it changed. A level above 100 % is reported as 100 %."""
        level = min(percent, _FULL_BATTERY)
        if level != self._last_battery:
            self._last_battery = level
            self._batteries.send(level)


def weight_from(reading: WeightReading) -> Weight:
    """Convert a decoded weight item."""
    return Weight(
        value=reading.value,
        unit=reading.unit,
        decimal_places=reading.decimal_places,
        is_stable=reading.is_stable,
    )


def timer_from(reading: TimerReading) -> ScaleTimer:
    """Convert a decoded timer item."""
    return ScaleTimer(elapsed=reading.elapsed_tenths / _TENTHS_PER_SECOND, state=reading.state)


def status_from(reading: StatusReading) -> ScaleStatus:
    """Convert a decoded status message. A battery level above 100 % becomes 100 %."""
    return ScaleStatus(
        battery_percent=min(reading.battery_percent, _FULL_BATTERY), unit=reading.unit
    )
