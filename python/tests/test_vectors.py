"""Drives every case of the shared test vectors in ``protocol/vectors``."""

from __future__ import annotations

from decimal import Decimal

import pytest

from acaia_sdk import EventIntervals, TimerState, WeightUnit
from acaia_sdk._protocol.checksum import checksum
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
    BatteryReading,
    EventItem,
    TimerReading,
    WeightReading,
    event_items,
)
from acaia_sdk._protocol.frame import Frame
from acaia_sdk._protocol.frame_assembler import AssemblerOutput, FrameAssembler, FrameFailure
from acaia_sdk._protocol.scale_model import model_for_name, needs_heartbeat
from acaia_sdk._protocol.status_message import status_reading
from tests.support import VECTORS, hex_bytes, load_cases

Case = dict[str, object]


def cases(name: str) -> list[object]:
    """The cases of a vector file as pytest parameters, named after each case."""
    return [pytest.param(case, id=str(case["name"])) for case in load_cases(name)]


def text(case: Case, key: str) -> str:
    """A string field of a case."""
    value = case[key]
    assert isinstance(value, str)
    return value


def test_every_vector_file_is_covered() -> None:
    """A new vector file must get a test here."""
    files = {path.stem for path in VECTORS.glob("*.json")}
    assert files == {"checksum", "commands", "frames", "events", "status", "models"}


@pytest.mark.parametrize("case", cases("checksum"))
def test_checksum(case: Case) -> None:
    """Section 3: the checksum of a payload."""
    assert checksum(hex_bytes(text(case, "payload"))) == hex_bytes(text(case, "checksum"))


#: The command each case of ``commands.json`` describes.
COMMANDS: dict[str, Command] = {
    "heartbeat": Heartbeat(),
    "identify": Identify(),
    "notification_request": NotificationRequest.of(EventIntervals()),
    "notification_request_weight_0_5_s": NotificationRequest.of(EventIntervals(weight=0.5)),
    "notification_request_timer_0_2_s": NotificationRequest.of(EventIntervals(timer=0.2)),
    "notification_request_battery_60_s": NotificationRequest.of(EventIntervals(battery=60)),
    "tare": Tare(),
    "timer_start": TimerCommand(TimerAction.START, 0),
    "timer_reset": TimerCommand(TimerAction.RESET, 0),
    "timer_stop": TimerCommand(TimerAction.STOP, 0),
    "timer_stop_counter_05": TimerCommand(TimerAction.STOP, 0x05),
    "timer_reset_counter_06": TimerCommand(TimerAction.RESET, 0x06),
    "timer_start_counter_ff": TimerCommand(TimerAction.START, 0xFF),
    "status_request": StatusRequest(),
}


@pytest.mark.parametrize("case", cases("commands"))
def test_command(case: Case) -> None:
    """Section 5: every command produces the frame of the vector."""
    frame = hex_bytes(text(case, "frame"))
    command = COMMANDS[text(case, "name")]
    assert command.frame.data == frame
    assert command.frame.type == hex_bytes(text(case, "type"))[0]
    assert command.frame.payload == hex_bytes(text(case, "payload"))


def expected_output(result: object) -> AssemblerOutput:
    """The assembler output a result of ``frames.json`` describes."""
    assert isinstance(result, dict)
    if "error" in result:
        return FrameFailure(result["error"])
    return Frame(hex_bytes(result["type"])[0], hex_bytes(result["payload"]))


@pytest.mark.parametrize("case", cases("frames"))
def test_frames(case: Case) -> None:
    """Section 3.2: the receiver finds the frames in the notifications."""
    chunks = case["chunks"]
    results = case["results"]
    assert isinstance(chunks, list)
    assert isinstance(results, list)
    assembler = FrameAssembler()
    outputs: list[AssemblerOutput] = []
    for chunk in chunks:
        assembler, found = assembler.feed(hex_bytes(chunk))
        outputs.extend(found)
    assert outputs == [expected_output(result) for result in results]


def expected_item(item: dict[str, object]) -> EventItem:
    """The event item a vector item describes."""
    kind = item["kind"]
    if kind == "weight":
        reading = WeightReading(
            raw_value=int(str(item["raw"])),
            decimal_places=int(str(item["decimals"])),
            is_stable=bool(item["stable"]),
            is_negative=bool(item["negative"]),
        )
        assert reading.value == Decimal(str(item["value"]))
        assert str(reading.value) == item["value"]
        assert reading.unit is WeightUnit(item["unit"])
        return reading
    if kind == "battery":
        return BatteryReading(int(str(item["percent"])))
    state = item.get("state")
    return TimerReading(
        minutes=int(str(item["minutes"])),
        seconds=int(str(item["seconds"])),
        tenths=int(str(item["tenths"])),
        state=None if state is None else TimerState(state),
    )


@pytest.mark.parametrize("case", cases("events"))
def test_events(case: Case) -> None:
    """Sections 6.1 to 6.4: the items of an event message."""
    items = case["items"]
    timer_length = case["timer_length"]
    assert isinstance(items, list)
    assert isinstance(timer_length, int)
    decoded = event_items(hex_bytes(text(case, "payload")), timer_length)
    assert decoded == [expected_item(item) for item in items]


@pytest.mark.parametrize("case", cases("status"))
def test_status(case: Case) -> None:
    """Section 6.5: the battery level and the unit of a status message."""
    unit_offset = case.get("unit_offset")
    assert unit_offset is None or isinstance(unit_offset, int)
    reading = status_reading(hex_bytes(text(case, "payload")), unit_offset)
    battery = case["battery"]
    if battery is None:
        assert reading is None
        return
    assert reading is not None
    assert reading.battery_percent == battery
    unit = case.get("unit")
    assert reading.unit == (None if unit is None else WeightUnit(unit))


@pytest.mark.parametrize("case", cases("models"))
def test_models(case: Case) -> None:
    """Sections 2.1, 5.1, 5.5, and 7: the model, the heartbeat, and the timer by advertised name."""
    name = text(case, "name")
    model = model_for_name(name)
    assert (model.value if model is not None else None) == case["model"]
    assert needs_heartbeat(name) == case["heartbeat"]
    assert (model is not None and model.has_timer) == case["timer"]
