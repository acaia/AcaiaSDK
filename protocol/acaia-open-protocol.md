# Acaia Open Protocol

> **Version:** 1.0

## 1. Scope and versioning

This document describes how an application connects to an Acaia scale over Bluetooth Low Energy and uses four functions:

- **Weight**: receive the current weight.
- **Tare**: set the current weight as zero.
- **Timer**: receive the timer value, and start, stop, and reset the timer.
- **Battery**: receive the battery level.

All other scale functions are outside the scope of this document.

This is version 1.0 of this document. Later versions add models and clarifications. They do not change the meaning of anything already published.

Conventions used in this document:

- Bytes are written in hexadecimal, for example `EF DD`.
- The *application* is the software that connects to the scale.
- Multi-byte integers are little-endian.
- Bit 0 is the least significant bit of a byte.
- Indices start at 0.

Send only the commands in section 5. See the warning in section 9.

## 2. Bluetooth

### 2.1 Finding a scale

A scale advertises a local name. The name identifies the model by its prefix. Section 7 lists the prefix for each model.

The name must begin with the prefix. Compare the letters A to Z without regard to case, and every other character exactly. Do not trim or otherwise change the name before comparing.

When a name begins with more than one prefix, the longest prefix identifies the model.

### 2.2 Services and characteristics

A scale offers one of three services. After connecting, discover the services of the scale and use the one it offers. Do not choose the service from the name of the scale.

| Service | Notify characteristic (scale to application) | Write characteristic (application to scale) |
| --- | --- | --- |
| `1820` | `2A80` | `2A80` |
| `49535343-FE7D-4AE5-8FA9-9FAFD205E455` | `49535343-1E4D-4BD9-BA61-23C647249616` | `49535343-8841-43F4-A8D4-ECBE34729BB3` |
| `0000FE40-CC7A-482A-984A-7F2ED5B3E58F` | `0000FE42-8E22-4541-9D4C-21EDAE82ED19` | `0000FE41-8E22-4541-9D4C-21EDAE82ED19` |

`1820` and `2A80` are 16-bit UUIDs. A scale that offers the service `1820` uses one characteristic for both directions.

Discover the characteristics of the service, then enable notifications on the notify characteristic.

Write commands to the write characteristic using Write Without Response.

The frame format, the connection sequence, the commands, and the messages in the rest of this document are the same for the three services.

### 2.3 Sizes

Every command in this document is 20 bytes or shorter and fits in one write at the default ATT MTU.

Exchange the ATT MTU after connecting, before enabling notifications. A scale can stay silent until the MTU has been exchanged: it accepts the connection and the commands, and sends no message. The size that results does not matter.

Some Bluetooth stacks exchange the MTU on their own, for example Core Bluetooth on iOS and macOS. Others do not, for example Android, where the application must request an MTU, such as 247.

A message from the scale can be longer than one notification, and one notification can contain more than one message. Treat the notification values as a continuous stream of bytes. Section 3.2 describes how to find frames in that stream.

## 3. Frame format

Every message in either direction is one frame.

| Offset | Size | Content |
| --- | --- | --- |
| 0 | 2 | Header: `EF DD` |
| 2 | 1 | Message type |
| 3 | n | Payload |
| 3 + n | 2 | Checksum |

The checksum covers the payload only. It does not cover the header or the message type.

- The first checksum byte is the sum of the payload bytes at even indices (0, 2, 4, …), modulo 256.
- The second checksum byte is the sum of the payload bytes at odd indices (1, 3, 5, …), modulo 256.

```
first = 0
second = 0
for i in 0 ..< payload.length:
    if i is even: first  = (first  + payload[i]) mod 256
    else:         second = (second + payload[i]) mod 256
```

Example: the heartbeat command has message type `00` and payload `02 00`. The checksum is `02 00`, and the frame is:

```
EF DD 00 02 00 02 00
```

### 3.1 Payload length

For commands, the payload length is fixed for each message type. Section 5 gives the payload of every command.

An application receives three message types. For `08` and `0C`, the first payload byte is the payload length. The length counts every payload byte, including the length byte itself. For `0D`, the timer message (section 6.8), the payload is always 2 bytes and has no length byte.

Example: an event message from the scale, with a 13-byte payload (`0D` = 13):

```
EF DD 0C 0D 05 1A 00 00 00 01 0C 07 00 00 00 00 2F 11
└─┬─┘ ├┘ └──────────────────┬──────────────────┘ └─┬─┘
header│                  payload                checksum
     type
```

### 3.2 Receiving frames

Keep the received bytes in a buffer and repeat these steps:

1. Find the header `EF DD`. Discard any bytes before it. If the buffer does not contain a header, wait for more bytes. Keep a final `EF`, because the `DD` can arrive in the next notification.
2. Read the message type, the byte after the header. If it is `0D`, the payload length is 2: continue with step 4. If it is not `08` or `0C`, discard the two header bytes and return to step 1.
3. Read the length, the byte after the message type. If it is 0, discard the two header bytes and return to step 1.
4. Wait until the buffer holds the whole frame: 3 bytes, plus the payload length, plus 2 checksum bytes.
5. Compute the checksum of the payload. If it does not match the two checksum bytes, discard the two header bytes and return to step 1.
6. The frame is valid. Process it, remove it from the buffer, and return to step 1.

A scale can send message types that this document does not describe. Step 2 skips them.

## 4. Connection sequence

1. Connect, discover the service and characteristics (section 2.2), exchange the ATT MTU (section 2.3), and enable notifications.
2. If the name of the scale begins with `PROCHBT` (section 5.1), send the heartbeat command. Send it again every 2 seconds for as long as the connection is open. Skip this step for every other scale.
3. Send the identify command, immediately after the first heartbeat if one was sent.
4. Wait 150 ms, then send the notification request command.
5. If the scale has sent no message 1 second after the identify command, send the identify command again and repeat step 4. Do this every second until a message arrives. A scale that is not yet ready when the first identify command arrives does not act on it.

The scale then sends event messages and status messages continuously (section 6). It can start sending them before step 4.

To receive a status message at once, send the status request command (section 5.6) at any time after step 4.

The application does not receive a reply to any of these commands. The arrival of event messages shows that the connection is working.

To detect a lost connection, treat the connection as lost when no valid frame has arrived for 5 seconds, and disconnect.

To end a session, disconnect. No command is needed.

## 5. Commands

These are the only messages an application sends.

| Command | Type | Payload | Frame |
| --- | --- | --- | --- |
| Heartbeat | `00` | `02 00` | `EF DD 00 02 00 02 00` |
| Identify | `0B` | `30 31 32 33 34 35 36 37 38 39 30 31 32 33 34` | `EF DD 0B 30 31 32 33 34 35 36 37 38 39 30 31 32 33 34 9A 6D` |
| Notification request | `0C` | `09 00 01 01 02 02 05 03 04` | `EF DD 0C 09 00 01 01 02 02 05 03 04 15 06` |
| Tare | `04` | `00` | `EF DD 04 00 00 00` |
| Timer start | `0D` | `nn 00` | `EF DD 0D nn 00 nn 00` |
| Timer reset | `0D` | `nn 01` | `EF DD 0D nn 01 nn 01` |
| Timer stop | `0D` | `nn 02` | `EF DD 0D nn 02 nn 02` |
| Status request | `06` | `00` | `EF DD 06 00 00 00` |

`nn` is the counter of the timer command (section 5.5). The notification request is shown with the usual intervals (section 5.3).

### 5.1 Heartbeat

Tells the scale that the application is still connected.

Only the original Pearl needs the heartbeat. Its name begins with `PROCHBT` (section 7). A Lunar can advertise a name with the same prefix, and the name does not tell the two apart. Send the heartbeat every 2 seconds (section 4) to every scale whose name begins with `PROCHBT`.

Do not send the heartbeat to any other scale. Decide by the name, not by the model: a Pearl or a Lunar whose name begins with any other prefix does not need it.

### 5.2 Identify

Identifies the application to the scale. The payload is the 15 ASCII characters `012345678901234`. It is the same for every application and every scale.

### 5.3 Notification request

Asks the scale to send event messages, and sets how often it sends each kind of item. The payload has 9 bytes:

```
09 00 ww 01 bb 02 tt 03 04
```

| Byte | Meaning | Unit | Values |
| --- | --- | --- | --- |
| `ww` | Weight interval: the time between two weight items | 0.1 seconds | `01` (0.1 seconds) to `FF` (25.5 seconds) |
| `bb` | Battery interval: the time between two battery items | 10 seconds | `01` (10 seconds) to `FF` (2550 seconds) |
| `tt` | Timer interval: the time between two timer items | 0.1 seconds | `01` (0.1 seconds) to `FF` (25.5 seconds) |

The other 6 bytes are constants. Send exactly these 9 bytes.

The usual values are `ww` = `01`, `bb` = `02`, and `tt` = `05`: the weight every 0.1 seconds, the battery level every 20 seconds, and the timer every 0.5 seconds. The table in section 5 shows this frame.

To change the intervals during a connection, send the notification request again with other values. The scale does not confirm the command. The time between the items shows the result. Not every model follows every interval: Onyx sends a timer item with every weight item.

Example: a weight item every 0.5 seconds, with the usual battery and timer intervals.

```
EF DD 0C 09 00 05 01 02 02 05 03 04 19 06
```

Example: the weight every 0.1 seconds, the battery level every 20 seconds, and the timer every 0.2 seconds.

```
EF DD 0C 09 00 01 01 02 02 02 03 04 12 06
```

### 5.4 Tare

Sets the current weight as zero. The weight in the event messages returns to zero within about half a second.

### 5.5 Timer

The first payload byte is a counter. It is `00` in the first timer command of a connection. Add 1 for every timer command that follows. After `FF` it returns to `00`.

Example: stop, reset, and start, as the sixth, seventh, and eighth timer command of a connection.

```
EF DD 0D 05 02 05 02    stop
EF DD 0D 06 01 06 01    reset
EF DD 0D 07 00 07 00    start
```

The second payload byte selects the action:

| Action | Value | Effect |
| --- | --- | --- |
| Start | `00` | The timer starts counting. |
| Reset | `01` | The timer returns to zero and to the ready state. |
| Stop | `02` | The timer stops and keeps its value. |

The timer has three states: ready, running, and stopped. On Onyx and Pyxis2:

- Start in the ready state starts the timer.
- Start in the running state has no effect.
- Stop in the running state stops the timer.
- Start in the stopped state is ignored. Send reset first, then start.
- Reset in the stopped state returns the timer to zero and to the ready state.

For the other models, this document does not specify the effect of a command in each state.

Umbra and Umbra Duo have no timer. Do not send the timer command to them. They send no timer item.

A scale whose name begins with `ACAIAS` but not with `ACAIAS-P` is treated as Umbra (section 7). Do not send the timer command to it either.

Do not send two timer commands directly one after the other. The commands are written without response, and a scale can miss the second one. Wait at least 250 ms between them, for example between reset and start.

The scale does not confirm a command. The timer item in the event messages shows the result (section 6.3).

Pyxis2 sends a timer message when its timer changes on the scale itself (section 6.8).

### 5.6 Status request

Asks the scale for its status. The scale answers with one status message (section 6.5).

A scale also sends status messages without a request. Onyx sends one about every second.

## 6. Messages from the scale

### 6.1 Event message

Message type `0C`. The payload is the length byte followed by one or more items. Each item is one id byte followed by its data.

| Item | Id | Data length |
| --- | --- | --- |
| Weight | `05` | 6 bytes |
| Battery | `06` | 1 byte |
| Timer | `07` | 3 or 4 bytes, by model (section 7) |
| Key | `08` | 1 byte |
| Acknowledgement | `0B` | 2 bytes |

One message can contain several items, in any combination. Read items until the payload ends.

The data of the key item and of the acknowledgement item is not part of this document. Pass over these two items by their length and read the items that follow. Some models send the timer value or the weight only after one of them, so a client that stops at these items does not see the timer.

A scale can send items with other ids. Their lengths are not part of this document. When an item has an id that is not in the table, stop reading that message and keep the items already read.

Example: the payload `0D 05 1A 00 00 00 01 0C 07 00 00 00 00` contains a weight item and a timer item.

```
0D                      length: 13 bytes
05 1A 00 00 00 01 0C    weight item
07 00 00 00 00          timer item
```

Example: the payload `08 0B 00 00 07 00 08 05` contains an acknowledgement item and a timer item of 3 bytes.

```
08             length: 8 bytes
0B 00 00       acknowledgement item, passed over
07 00 08 05    timer item: 0 minutes, 8.5 seconds
```

### 6.2 Weight item

| Offset | Size | Content |
| --- | --- | --- |
| 0 | 4 | Value: unsigned 32-bit integer |
| 4 | 1 | Decimal places |
| 5 | 1 | Flags |

Flags:

| Bit | Meaning |
| --- | --- |
| 0 | 0: the weight is stable. 1: the weight is still changing. |
| 1 | 0: the weight is positive or zero. 1: the weight is negative. |
| 2 to 7 | Reserved. Ignore. |

The weight is the value divided by 10 to the power of the decimal places, negated when bit 1 is set.

The item does not carry the unit. The decimal places indicate it:

| Decimal places | Unit |
| --- | --- |
| 0, 1, or 2 | Grams |
| 3, 4, or 5 | Ounces |

Cinco and Pyxis send a decimal places byte that is not correct. Section 6.7 describes what to use instead.

A weight item with more than 5 decimal places is not valid. Stop reading that message and keep the items already read.

Examples:

| Item data | Value | Decimal places | Flags | Weight |
| --- | --- | --- | --- | --- |
| `1A 00 00 00 01 0C` | 26 | 1 | stable, positive | 2.6 g |
| `1B 00 00 00 01 0D` | 27 | 1 | changing, positive | 2.7 g |
| `01 00 00 00 01 0E` | 1 | 1 | stable, negative | −0.1 g |
| `EF 04 00 00 01 0D` | 1263 | 1 | changing, positive | 126.3 g |

### 6.3 Timer item

| Offset | Size | Content |
| --- | --- | --- |
| 0 | 1 | Minutes |
| 1 | 1 | Seconds, 0 to 59 |
| 2 | 1 | Tenths of a second, 0 to 9 |
| 3 | 1 | State. Present only when the item is 4 bytes long. |

State:

| Value | State |
| --- | --- |
| `00` | Ready: the timer is at zero and not counting. |
| `01` | Running |
| `02` | Stopped: the timer is not counting and keeps its value. |

The elapsed time in seconds is minutes × 60 + seconds + tenths ÷ 10.

After a timer reset command (section 5.5), some models send zero minutes and zero seconds but a tenths byte that is not zero. For example, Pearl sends `00 00 02` after a reset, whatever value the timer had. Treat the timer as zero while the scale repeats this item after a reset.

Examples, 4-byte items:

| Item data | Elapsed time | State |
| --- | --- | --- |
| `00 00 00 00` | 0.0 s | Ready |
| `00 01 00 01` | 1.0 s | Running |
| `00 02 09 02` | 2.9 s | Stopped |

### 6.4 Battery item

One byte: the battery level as a percentage, 0 to 100.

### 6.5 Status message

Message type `08`.

| Offset | Size | Content |
| --- | --- | --- |
| 0 | 1 | Payload length |
| 1 | 1 | Bits 0 to 6: battery level as a percentage, 0 to 100. Bit 7: reserved. |
| 2 or 4, by model (section 7) | 1 | Bits 0 to 6: unit. Bit 7: reserved. |
| Every other byte | — | Reserved. Ignore. |

Unit:

| Unit value | Unit |
| --- | --- |
| `01` or `05` | Ounces |
| Any other value | Grams |

Onyx does not report the unit in the status message. On Onyx, the byte at offset 2 and the byte at offset 4 are reserved.

A payload can end before the offset of the unit. It then carries no unit.

Use only the fields in this table. The remaining bytes differ between models and firmware versions, and their number can change.

Examples:

| Payload | Model | Battery level | Unit |
| --- | --- | --- | --- |
| `17 64 01 04 01 01 00 00 01 00 05 01 01 01 01 01 01 01 01 01 00 03 01` | Onyx | 100 % | Not reported |
| `03 5A 05` | A model with the unit at offset 2 | 90 % | Ounces |
| `05 5A 00 01 02` | A model with the unit at offset 4 | 90 % | Grams |

### 6.6 Battery level

A scale reports its battery level in a battery item, in a status message, or in both. Accept both. Section 7 lists what each model sends.

### 6.7 Weight on Cinco and Pyxis

On Cinco and Pyxis, ignore the decimal places byte of the weight item. Take the number of decimal places from the unit in the most recent status message (section 6.5):

| Unit | Decimal places |
| --- | --- |
| Ounces | 4 |
| Grams | 2 |

Before the first status message arrives, use grams.

Example: the weight item data `D2 04 00 00 01 00` has the value 1234.

| Most recent status payload | Unit | Weight |
| --- | --- | --- |
| `03 5A 02` | Grams | 12.34 g |
| `03 5A 05` | Ounces | 0.1234 oz |

### 6.8 Timer message

Message type `0D`, which is also the type of the timer command. Pyxis2 sends it when its timer changes on the scale itself, for example when a button of the scale is pressed. The payload has 2 bytes and no length byte.

| Offset | Size | Content |
| --- | --- | --- |
| 0 | 1 | Ignore. |
| 1 | 1 | What happened to the timer. |

| Value | Meaning | Timer state |
| --- | --- | --- |
| `00` | The timer started. | Running |
| `01` | The timer was reset to zero. | Ready |
| `02` | The timer stopped and keeps its value. | Stopped |

Example: `EF DD 0D 00 02 00 02` tells that the timer stopped.

The timer item of Pyxis2 has no state byte (section 7). The timer message gives the state instead. This document does not specify whether Pyxis2 also sends the message after a timer command from the application. After sending a timer command, treat the state as unknown until the next timer message.

Ignore a timer message from any other model.

## 7. Models

The name of a scale identifies its model (section 2.1).

| Name prefix | Model |
| --- | --- |
| `ACAIAL` | Lunar |
| `ACAIAM-O` | Onyx |
| `ACAIAP` | Pearl |
| `ACAIAS` | Not given by the name. Treat as Umbra. |
| `ACAIAS-P` | Pyxis2 / Pyxis Black |
| `CINCO` | Cinco |
| `COSMO` | Cosmo |
| `INFOS` | Pearl or Lunar. Treat as Pearl. |
| `LUNAR-` | Lunar |
| `PEARL` | Pearl |
| `PEARLS` | Pearl S |
| `PROCHBT` | Pearl or Lunar. Treat as Pearl. |
| `PYXIS` | Pyxis |
| `UMBRA` | Umbra or Umbra Duo |

`PEARLS` begins with `PEARL`, and `ACAIAS-P` begins with `ACAIAS`. The longest prefix identifies the model (section 2.1).

Send the heartbeat command only to a scale whose name begins with `PROCHBT` (section 5.1).

The models differ in four ways:

| Model | Timer item | Battery level | Unit in the status message | Decimal places of the weight |
| --- | --- | --- | --- | --- |
| Onyx | 4 bytes, with state | Status message, about once per second | Not reported | From the weight item |
| Cinco, Pyxis | 3 bytes, without state | Battery item, status message, or both | Offset 2 | From the status message (section 6.7) |
| Lunar, Pearl, Pearl S | 3 bytes, without state | Battery item, status message, or both | Offset 2 | From the weight item |
| Cosmo, Pyxis2, Umbra, Umbra Duo | 3 bytes, without state | Battery item, status message, or both | Offset 4 | From the weight item |

Onyx sends an event message about every 100 ms. Each one contains a weight item and a timer item.

Every model other than Onyx sends a timer item without a state byte. Of these models, only Pyxis2 reports the timer state: it sends a timer message (section 6.8). An application cannot read the timer state from the others.

## 8. Compatibility

For the models in section 7, firmware updates keep the following unchanged:

- the frame format in section 3,
- the connection sequence in section 4,
- the commands in section 5,
- the items and fields in section 6.

Firmware updates can add message types, add item ids, and change reserved bits and bytes. An implementation that follows sections 3.2, 6.1, and 6.5 ignores all of these.

## 9. Warning

Send only the commands in section 5, with exactly the payloads shown.

A scale accepts message types that this document does not describe. Sending them can change the scale's settings or leave the scale in a state that needs service. Acaia does not support applications that send them.

## 10. Test vectors

The [`vectors`](vectors/) directory contains test data for every section of this document: checksums, command frames, frame reception, event items, status messages, and model names. Every example in this document appears there with identical bytes.

## License

Copyright 2026 Acaia Corp.

This document is licensed under the [Creative Commons Attribution 4.0 International License](LICENSE) (CC BY 4.0).
