# Test vectors

Shared test data for implementations of the [Acaia Open Protocol](../acaia-open-protocol.md). The SDK's unit tests on every platform read these files, and independent implementations can use them the same way.

Every example frame in the specification appears in these files with identical bytes.

## Conventions

- Bytes are written as two-digit uppercase hexadecimal, separated by single spaces. An empty byte string is `""`.
- Every file is a JSON object with `schema` (currently `1`), `description`, and `cases`.
- Every case has a `name`, unique within its file, and a `source`:

| `source` | Meaning |
| --- | --- |
| `capture` | Bytes recorded from a scale. `device` names the model and firmware. A `note` says so when the bytes are real but their grouping into chunks is synthetic. |
| `legacy-sdk` | Constructed from the behaviour of an earlier Acaia SDK. |
| `derived` | Constructed from the specification to cover an edge case. |

## Files

### `checksum.json`

Section 3 of the specification.

| Field | Meaning |
| --- | --- |
| `payload` | Payload bytes. |
| `checksum` | The two checksum bytes for that payload. |

### `commands.json`

Section 5. Each case is one command an application sends.

| Field | Meaning |
| --- | --- |
| `type` | Message type byte. |
| `payload` | Payload bytes. |
| `frame` | The complete frame to write to the scale. |

### `frames.json`

Section 3.2. Each case feeds a receiver a sequence of notification values and lists what it must report.

| Field | Meaning |
| --- | --- |
| `chunks` | Notification values, in the order they arrive. |
| `results` | What the receiver reports, in order. Each entry is a frame, `{"type", "payload"}`, or an error, `{"error"}`. |

`error` is `checksum` when the checksum bytes do not match the payload, and `length` when the length byte is zero. After either error the receiver continues with the bytes that follow the rejected header.

### `events.json`

Section 6.1 to 6.4. Each case is the payload of one event message.

| Field | Meaning |
| --- | --- |
| `payload` | Payload of a type `0C` message, including its length byte. |
| `timer_length` | Length in bytes of the timer item for the model in use: `3` or `4`. |
| `items` | The items the payload contains, in order. |

Items by `kind`:

| `kind` | Fields |
| --- | --- |
| `weight` | `value`: the signed weight as a decimal string. `raw`: the unsigned integer value. `decimals`: number of decimal places. `unit`: `g` or `oz`. `stable` and `negative`: booleans. |
| `timer` | `minutes`, `seconds`, `tenths`: integers. `state`: `ready`, `running`, or `stopped`, or `null` when the timer item has no state byte. |
| `battery` | `percent`: integer. |

`value` is a string so that implementations can compare it without floating-point rounding.

### `status.json`

Section 6.5 and section 6.7. Each case is the payload of one status message.

| Field | Meaning |
| --- | --- |
| `payload` | Payload of a type `08` message, including its length byte. |
| `battery` | Battery percentage, or `null` when the payload is too short to contain it. |
| `unit_offset` | Offset of the unit byte for the model in use: `2` or `4`. Absent in the cases for a model that does not report the unit. |
| `unit` | Present with `unit_offset`: `g` or `oz`, or `null` when the payload is too short to contain the unit. |

### `models.json`

Section 2.1, section 5.1, section 5.5, and section 7.

| Field | Meaning |
| --- | --- |
| `name` | An advertised Bluetooth name. |
| `model` | The model the name identifies: `cinco`, `cosmo`, `lunar`, `onyx`, `pearl`, `pearl_s`, `pyxis`, `pyxis_2`, or `umbra`. `pearl_or_lunar` for the prefixes `INFOS` and `PROCHBT`, and `other` for the prefix `ACAIAS`: the name identifies a supported scale but not its model. `null` when the name does not identify a supported scale. |
| `heartbeat` | Whether the application sends the heartbeat command to this scale (section 5.1). `true` only for names that begin with `PROCHBT`. |
| `timer` | Whether the application sends timer commands to this scale (section 5.5). `false` for the models `umbra` and `other`, which have no timer, and when `model` is `null`. |

## License

The test vectors are licensed under the [Apache License, Version 2.0](../../LICENSE), the same license as the SDK.
