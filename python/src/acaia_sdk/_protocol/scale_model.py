"""The scale models the SDK supports. See sections 2.1, 5.1, and 7 of the Acaia Open Protocol."""

from __future__ import annotations

from enum import Enum


class ScaleModel(Enum):
    """A scale model the SDK supports. The value is the name used in the test vectors."""

    CINCO = "cinco"
    """Cinco."""

    COSMO = "cosmo"
    """Cosmo."""

    LUNAR = "lunar"
    """Lunar."""

    ONYX = "onyx"
    """Onyx."""

    OTHER = "other"
    """A scale of the same family as Umbra whose name does not give its model."""

    PEARL = "pearl"
    """Pearl."""

    PEARL_OR_LUNAR = "pearl_or_lunar"
    """A Pearl or a Lunar. The name does not say which."""

    PEARL_S = "pearl_s"
    """Pearl S."""

    PYXIS = "pyxis"
    """Pyxis."""

    PYXIS_2 = "pyxis_2"
    """Pyxis2."""

    UMBRA = "umbra"
    """Umbra and Umbra Duo."""

    @property
    def timer_item_length(self) -> int:
        """The length in bytes of the timer item this model sends: 4 with the state, else 3."""
        return 4 if self is ScaleModel.ONYX else 3

    @property
    def sends_timer_messages(self) -> bool:
        """Whether this model sends a timer message when its timer changes on the scale itself."""
        return self is ScaleModel.PYXIS_2

    @property
    def has_timer(self) -> bool:
        """Whether this model has a timer.

        Umbra and Umbra Duo have none, and a scale whose name does not give its model is treated
        as Umbra (sections 5.5 and 7).
        """
        return self not in (ScaleModel.UMBRA, ScaleModel.OTHER)

    @property
    def reads_decimal_places_from_status(self) -> bool:
        """Whether the decimal places of a weight come from the status unit (section 6.7)."""
        return self in (ScaleModel.CINCO, ScaleModel.PYXIS)

    @property
    def status_unit_index(self) -> int | None:
        """The index of the unit byte in the status message, or ``None`` when not reported."""
        if self is ScaleModel.ONYX:
            return None
        if self in _UMBRA_FAMILY:
            return _UMBRA_FAMILY_STATUS_UNIT_INDEX
        return _STANDARD_STATUS_UNIT_INDEX


#: The index of the unit byte in the status message of most models.
_STANDARD_STATUS_UNIT_INDEX = 2

#: The index of the unit byte in the status message of Cosmo, Pyxis2, and Umbra.
_UMBRA_FAMILY_STATUS_UNIT_INDEX = 4

#: The models whose status message has the unit at byte 4.
_UMBRA_FAMILY = frozenset(
    {ScaleModel.COSMO, ScaleModel.OTHER, ScaleModel.PYXIS_2, ScaleModel.UMBRA}
)

#: The prefixes of the Bluetooth names each model advertises, in uppercase.
#:
#: Some prefixes begin with another one: ``PEARLS`` with ``PEARL``, and ``ACAIAS-P`` with
#: ``ACAIAS``. The longest matching prefix identifies the model.
_NAME_PREFIXES: tuple[tuple[str, ScaleModel], ...] = (
    ("CINCO", ScaleModel.CINCO),
    ("COSMO", ScaleModel.COSMO),
    ("LUNAR-", ScaleModel.LUNAR),
    ("ACAIAL", ScaleModel.LUNAR),
    ("ACAIAM-O", ScaleModel.ONYX),
    ("ACAIAS", ScaleModel.OTHER),
    ("PEARL", ScaleModel.PEARL),
    ("ACAIAP", ScaleModel.PEARL),
    ("INFOS", ScaleModel.PEARL_OR_LUNAR),
    ("PROCHBT", ScaleModel.PEARL_OR_LUNAR),
    ("PEARLS", ScaleModel.PEARL_S),
    ("PYXIS", ScaleModel.PYXIS),
    ("ACAIAS-P", ScaleModel.PYXIS_2),
    ("UMBRA", ScaleModel.UMBRA),
)

#: The name prefix of the scales that get the heartbeat command: the original Pearl, and a
#: Lunar that advertises the same prefix.
_HEARTBEAT_NAME_PREFIX = "PROCHBT"

#: The ASCII lowercase letters and their uppercase forms. Other characters are left unchanged.
_ASCII_UPPERCASE = bytes.maketrans(b"abcdefghijklmnopqrstuvwxyz", b"ABCDEFGHIJKLMNOPQRSTUVWXYZ")


def _match(advertised_name: str) -> tuple[str, ScaleModel] | None:
    """Find the longest prefix that begins a name, and its model.

    Only the ASCII letters a to z are compared without regard to case, byte by byte in UTF-8, so
    that the match does not depend on the locale or on Unicode case rules. The name is not trimmed.
    """
    name = advertised_name.encode("utf-8", errors="surrogatepass").translate(_ASCII_UPPERCASE)
    matches = [entry for entry in _NAME_PREFIXES if name.startswith(entry[0].encode("ascii"))]
    return max(matches, key=lambda entry: len(entry[0]), default=None)


def model_for_name(advertised_name: str) -> ScaleModel | None:
    """Identify a model from an advertised Bluetooth name.

    Args:
        advertised_name: The local name from the scale's advertisement.

    Returns:
        The model, or ``None`` when the name is not that of a supported scale.
    """
    match = _match(advertised_name)
    return match[1] if match is not None else None


def needs_heartbeat(advertised_name: str) -> bool:
    """Whether a scale gets the heartbeat command. See section 5.1 of the Acaia Open Protocol.

    Only the original Pearl needs it. A Lunar can advertise the same prefix and gets it too,
    because the name does not tell the two apart. The name decides, not the model.

    Args:
        advertised_name: The local name from the scale's advertisement.

    Returns:
        ``True`` when the name is that of a supported scale and begins with ``PROCHBT``.
    """
    match = _match(advertised_name)
    return match is not None and match[0] == _HEARTBEAT_NAME_PREFIX
