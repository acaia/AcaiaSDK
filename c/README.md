# C

The C SDK, for espresso machines, grinders, and other embedded devices, and for Linux.

The core library, `acaia`, holds the whole protocol: it builds the commands, reassembles the frames, decodes the readings, and runs the connection sequence of a scale. It does no Bluetooth, no allocation, and no I/O, reads no clock, and has no global mutable state, so it runs on any Bluetooth stack: ESP-IDF NimBLE, Zephyr, the nRF5 SDK, BlueZ, or one of your own. Your code moves bytes between the stack and the library.

The optional library `acaia_linux` is a Bluetooth transport for Linux, built on BlueZ through `sd-bus`.

| Path | Content |
| --- | --- |
| [`include/acaia/`](include/acaia/) | The public headers. `acaia.h` includes all of the core. `linux.h` is the Linux transport. |
| [`src/`](src/) | The core library: six C files. |
| [`src/linux/`](src/linux/) | The Linux transport. |
| [`tests/`](tests/) | The unit tests, with the shared test vectors. |
| [`examples/linux-cli/`](examples/linux-cli/) | A command-line program for Linux that connects to a scale. |
| [`examples/porting/`](examples/porting/) | A skeleton that shows how to wire the core into a Bluetooth stack of your own. |

## Requirements

- A C99 compiler. The core uses only `<stdbool.h>`, `<stddef.h>`, `<stdint.h>`, and `<string.h>`.
- To build with CMake: CMake 3.20 or later.
- For the Linux transport: BlueZ 5.55 or later running on the system, `libsystemd` with its development files (`libsystemd-dev` on Debian and Ubuntu, `systemd-devel` on Fedora), and `pkg-config`. Access to Bluetooth on the system D-Bus, which most desktop distributions grant to the logged-in user.

## Building with CMake

```sh
cd c
cmake -S . -B build
cmake --build build
ctest --test-dir build
```

| Option | Default | Effect |
| --- | --- | --- |
| `ACAIA_BUILD_TESTS` | `ON` when `c/` is the top-level project | Builds the unit tests. |
| `ACAIA_BUILD_LINUX` | `ON` on Linux | Builds the Linux transport `acaia_linux`. |
| `ACAIA_BUILD_EXAMPLES` | `OFF` | Builds the examples. The Linux command-line program needs `ACAIA_BUILD_LINUX`. |
| `ACAIA_WARNINGS_AS_ERRORS` | `ON` when `c/` is the top-level project | Adds `-Werror`. |
| `ACAIA_SANITIZE` | `OFF` | Builds with AddressSanitizer and UndefinedBehaviorSanitizer. |
| `ACAIA_COVERAGE` | `OFF` | Builds with `--coverage`. |

The libraries compile with `-std=c99 -Wall -Wextra -Wpedantic`, and also `-Wshadow -Wconversion -Wstrict-prototypes`, on GCC and Clang.

### Installing

```sh
cmake -S . -B build -DCMAKE_INSTALL_PREFIX=/opt/acaia
cmake --build build
cmake --install build
```

Another CMake project then finds the SDK with `find_package`:

```cmake
find_package(acaia 0.1 REQUIRED)
target_link_libraries(my_app PRIVATE acaia::acaia)          # the core
target_link_libraries(my_app PRIVATE acaia::acaia_linux)    # the Linux transport, when installed
```

Pass `-DCMAKE_PREFIX_PATH=/opt/acaia` when the prefix is not a standard one.

### Adding the source to a CMake project

```cmake
add_subdirectory(path/to/acaia-sdk/c acaia)
target_link_libraries(my_app PRIVATE acaia::acaia)
```

## Using in firmware

The core needs no build system of its own. Add the six files of `src/*.c` (not `src/linux/`) to your firmware's sources, and `include/` to its include path. For example, in an ESP-IDF component:

```cmake
idf_component_register(
  SRCS "acaia/src/assembler.c" "acaia/src/common.c" "acaia/src/messages.c"
       "acaia/src/model.c" "acaia/src/protocol.c" "acaia/src/session.c"
  INCLUDE_DIRS "acaia/include")
```

and in Zephyr:

```cmake
target_sources(app PRIVATE ${ACAIA}/src/assembler.c ${ACAIA}/src/common.c ${ACAIA}/src/messages.c
                           ${ACAIA}/src/model.c ${ACAIA}/src/protocol.c ${ACAIA}/src/session.c)
target_include_directories(app PRIVATE ${ACAIA}/include)
```

What the core asks of the firmware:

- **Memory.** One `acaia_session` per scale, which you place where you like: static, on a stack, or in your own structure. It takes 392 bytes on a 64-bit target such as x86-64 or AArch64 Linux, and a little less on a 32-bit microcontroller. The core never allocates.
- **Time.** Every call that can act takes the time as an `acaia_time_ms`: a 32-bit millisecond count from any monotonic clock, such as `k_uptime_get_32()` or `esp_timer_get_time() / 1000`. The count may wrap around. Never pass a time earlier than one already given to the same session. Gaps between calls of up to about 49.7 days are handled.
- **A timer.** `acaia_session_next_deadline` says when the session next has work to do. Arm a one-shot timer for that time and call `acaia_session_advance` when it fires.
- **One thread.** A session is not thread-safe. Call it from one task, or behind a lock of your own. Sessions do not share state, so separate sessions can run on separate tasks.
- **No `printf`, no `malloc`, no `libm`.** Readings convert to `double` only when you call `acaia_weight_value`. The integer fields of `acaia_weight` serve firmware that avoids floating point.

The GATT UUIDs are in `acaia_gatt_service_at`, as strings and as bytes. The bytes are in the order the UUID is written. NimBLE's `BLE_UUID128_INIT` and Zephyr's `BT_UUID_INIT_128` take them in reverse order.

## Quick start

A scale needs four things from your Bluetooth code:

1. **Scan.** For each advertisement, `acaia_model_from_name` returns the model, or `ACAIA_MODEL_NONE` for a device that is not a supported scale. Keep `acaia_name_needs_heartbeat` for the session.
2. **Connect and discover.** Choose the service by discovery, not by name: take the first service of `acaia_gatt_service_at(0)`, `(1)`, `(2)` that the device offers. Then find its `notify` and `write` characteristics and enable notifications. Exchange the ATT MTU before you enable notifications: a scale can stay silent until then, and your Bluetooth stack may not exchange it on its own (section 2.3 of the specification).
3. **Run the session.** Start it, pass every notification to it, and call `acaia_session_advance` at its deadlines.
4. **Act on effects.** The session hands you commands to write and events to show.

```c
#include "acaia/acaia.h"

static acaia_session session;

/* Writes the commands and handles the events of the session. */
static void on_effect(void *context, const acaia_effect *effect)
{
    (void)context;
    if (effect->kind == ACAIA_EFFECT_SEND) {
        my_ble_write(effect->command.bytes, effect->command.length); /* Write Without Response */
        if (effect->command.kind == ACAIA_COMMAND_TIMER) {
            acaia_session_timer_written(&session, my_now_ms());
        }
    } else if (effect->event.kind == ACAIA_EVENT_WEIGHT) {
        double grams_or_ounces = acaia_weight_value(&effect->event.weight);
        my_show_weight(grams_or_ounces, effect->event.weight.unit, effect->event.weight.stable);
    }
}

static const acaia_effect_sink sink = { on_effect, NULL };

/* After discovery and enabling notifications. */
void my_on_link_ready(acaia_model model, bool needs_heartbeat)
{
    acaia_session_init(&session, model, needs_heartbeat, NULL);
    acaia_session_start(&session, my_now_ms(), &sink);
    my_arm_timer_for_next_deadline();
}

/* For every notification of the notify characteristic. */
void my_on_notification(const uint8_t *bytes, size_t length)
{
    acaia_session_receive(&session, bytes, length, my_now_ms(), &sink);
    my_arm_timer_for_next_deadline();
}

/* When the timer armed for the next deadline fires. */
void my_on_timer(void)
{
    acaia_session_advance(&session, my_now_ms(), &sink);
    my_arm_timer_for_next_deadline();
}

/* Commands, once the session has reported ACAIA_EVENT_READY. */
void my_on_tare_button(void)  { acaia_session_tare(&session, my_now_ms(), &sink); }
void my_on_start_button(void) { acaia_session_timer(&session, ACAIA_TIMER_START, my_now_ms(), &sink); }
```

Check every `acaia_result` in real code. The [porting example](examples/porting/) does, and runs as is.

`acaia_session_init` takes the intervals at which the scale reports the weight, the timer, and the battery level. `NULL` means 100 ms, 500 ms, and 20 seconds. `acaia_session_set_intervals` changes them during a connection. `acaia_session_request_status` asks the scale for its status: the battery level and, on the models that report it, the unit. The scale also sends its status by itself.

### Without a session

The lower layers can be used alone. `acaia_command_tare` and the other builders fill an `acaia_command` with a complete frame. `acaia_assembler_feed` reassembles frames from notifications, and `acaia_item_reader_next` and `acaia_status_parse` decode them. The session is built on these, and they are the code the test vectors check.

## The effects model

The session is the protocol without the Bluetooth: it does no I/O and reads no clock. Each call takes the current time and reports what to do through the sink it is given, one effect at a time:

- `ACAIA_EFFECT_SEND`: write `command.bytes` to the write characteristic, with Write Without Response.
- `ACAIA_EFFECT_EVENT`: something happened: `READY`, a `WEIGHT`, `TIMER`, `BATTERY`, or `STATUS` reading, a `FRAME_REJECTED`, or `LOST` when the scale has sent nothing for 5 seconds.

Effects arrive through a callback rather than an output array so that a call can produce any number of them (a notification can hold many frames) without a buffer size to choose, and so that the effects arrive in order while the call runs. The sink is passed to every call rather than stored, so the session holds no pointers to your code.

The callback must not call the session again, with one exception: `acaia_session_timer_written`, which it calls right after writing a timer command. Any other call from inside the callback returns `ACAIA_ERR_BUSY`.

The session handles the connection sequence of each model:

- It sends identify at once, after a heartbeat when the name starts with `PROCHBT`, and repeats identify every second until the scale sends a frame.
- It sends the notification request 150 ms after identify, with the intervals.
- It sends a heartbeat every 2 seconds to scales whose name starts with `PROCHBT`.
- It reports `READY` once the notification request has been sent and a frame has arrived.
- It reports `LOST` after 5 seconds without a frame, and closes. Disconnect then.
- It reassembles frames split across notifications or combined in one.

### Timer commands

Timer commands are queued, up to four, and sent one at a time, at least 250 ms apart. A scale can miss a timer command that follows the previous one too closely. The 250 ms count from the end of the previous write, not from when the session handed it over, because a write can wait in the Bluetooth stack. Call `acaia_session_timer_written` when the write of a timer command has completed: right after it in the callback for Write Without Response, or from the stack's write-complete event. Until then the next timer command waits, but for at most `ACAIA_TIMER_WRITE_TIMEOUT_MS` (1 second): if the call never comes, the write counts as finished then, and the queue moves on. `acaia_session_next_deadline` includes that timeout.

`acaia_session_timer` returns `ACAIA_ERR_NO_TIMER` on Umbra, which has no timer, and on a scale whose name begins with `ACAIAS` but not with `ACAIAS-P`, which is treated as Umbra. It returns `ACAIA_ERR_QUEUE_FULL` when four commands are waiting. The timer has three commands: start, stop, and reset.

## Errors

Every function that can fail returns `acaia_result`. `acaia_result_string` gives a sentence for each.

| Result | When |
| --- | --- |
| `ACAIA_OK` | The call succeeded. |
| `ACAIA_ERR_INVALID_ARGUMENT` | A pointer is `NULL`, or a value is out of range. |
| `ACAIA_ERR_INVALID_STATE` | The session has not started, has closed, or (for `acaia_session_timer_written`) has no timer write to complete. |
| `ACAIA_ERR_NOT_CONNECTED` | A command was sent before `READY` or after the session closed. |
| `ACAIA_ERR_NO_TIMER` | A timer command was sent to a scale without a timer. |
| `ACAIA_ERR_QUEUE_FULL` | Four timer commands are already waiting. |
| `ACAIA_ERR_BUSY` | The call was made from inside the effect callback, including `acaia_session_init` and `acaia_session_close` on the session that runs it. |

The Linux transport returns `acaia_linux_error`. `acaia_linux_error_string` gives a sentence for each.

| Error | When |
| --- | --- |
| `ACAIA_LINUX_BLUETOOTH_UNSUPPORTED` | BlueZ is not running, or the system has no adapter. |
| `ACAIA_LINUX_BLUETOOTH_POWERED_OFF` | The adapter is switched off. |
| `ACAIA_LINUX_BLUETOOTH_UNAUTHORIZED` | The D-Bus policy does not let the program use BlueZ. |
| `ACAIA_LINUX_SCALE_NOT_FOUND` | BlueZ does not know the address. Scan again. |
| `ACAIA_LINUX_CONNECTION_FAILED` | The connection could not be established. |
| `ACAIA_LINUX_TIMED_OUT` | The link did not open, or the services did not resolve, within the timeout. |
| `ACAIA_LINUX_SERVICE_NOT_FOUND` | The device does not offer a service of the protocol. |
| `ACAIA_LINUX_CONNECTION_LOST` | A write failed because the link dropped. |
| `ACAIA_LINUX_NOT_CONNECTED` | A write or disconnect without a connection. |
| `ACAIA_LINUX_INVALID_ARGUMENT` | A pointer is `NULL`, an address is malformed, a duration or timeout is out of range, or the handle is already connected. |
| `ACAIA_LINUX_SYSTEM_ERROR` | D-Bus or the system failed. |
| `ACAIA_LINUX_BUSY` | `acaia_linux_close`, `connect`, `process`, or `wait` was called from inside a callback of the transport. |
| `ACAIA_LINUX_SCAN_IN_PROGRESS` | A scan was started while another runs. |

## Linux transport

`acaia_linux` scans, connects, writes, and delivers notifications through BlueZ. It does not run a thread: you poll its file descriptor in your own loop, alongside the session's deadline.

```c
#include "acaia/acaia.h"
#include "acaia/linux.h"

acaia_linux_callbacks callbacks = { on_scan_result, on_notification, on_connection_lost, &app };
acaia_linux *bluetooth;
acaia_linux_open(&callbacks, &bluetooth);

acaia_linux_scan_start(bluetooth, NULL);      /* one window of 5 seconds */
/* ... acaia_linux_wait(bluetooth, -1) until on_scan_result has the list: copy the scale you
 * choose, since the list is valid only during the callback ... */

acaia_linux_connect(bluetooth, scale.address, ACAIA_LINUX_DEFAULT_CONNECT_TIMEOUT_MS);
/* Start a session. In its callback, write with acaia_linux_write. */

/* Loop: poll acaia_linux_fd with acaia_linux_poll_events, with a timeout that is the earlier of
 * acaia_linux_timeout_ms and the session's next deadline. Then call acaia_linux_process, which
 * runs on_notification, and acaia_session_advance. */

acaia_linux_disconnect(bluetooth);
acaia_linux_close(bluetooth);    /* returns an error, such as ACAIA_LINUX_BUSY inside a callback */
```

### Scanning

A scan listens for a window, 5 seconds unless `acaia_linux_scan_options` says otherwise, and then calls `scan_result` once with the scales heard in that window: strongest signal first, each scale once, at most `ACAIA_LINUX_SCAN_MAX_SCALES` (32, the strongest when more are heard, with `truncated` set). Every scan starts empty.

- **Single** (`continuous = false`, and the default for `NULL` options): one list, with `finished` set, and the scan is over. Start another scan to scan again, from the callback if you like.
- **Continuous** (`continuous = true`): a list after every window, until `acaia_linux_scan_stop`. The lists are independent, not cumulative: a scale still in range is in every list, one that has gone is missing from the next. Replace what you show with each list.

The list holds the supported scales heard advertising during the window. A scale that is connected, to this computer or to a phone, does not advertise and is not listed. `acaia_linux_scan_stop` cancels a scan without a further list, and `acaia_linux_connect` cancels a running scan. Bluetooth switched off, or the adapter or BlueZ going away, ends the scan with a result that carries the error and no list.

BlueZ keeps the devices it hears. At the end of each window the transport reads them once, so advertisements cost no work and no memory, and stops discovery; a continuous scan restarts it at once for the next window. Each window's list is independent because BlueZ drops the signal strength of its devices when discovery stops: that is an assumption about BlueZ not yet checked on real hardware.

The end of a window happens inside `acaia_linux_process`, so a scan that nobody processes does not end. `acaia_linux_wait` and `acaia_linux_timeout_ms` wake up for it.

### Callbacks

The callbacks run inside `acaia_linux_process`, `acaia_linux_wait`, and `acaia_linux_connect`. From a callback, `acaia_linux_close`, `acaia_linux_connect`, `acaia_linux_process`, and `acaia_linux_wait` return `ACAIA_LINUX_BUSY` and do nothing: do that after the call returns. The other functions may be called, including `acaia_linux_scan_stop` and `acaia_linux_scan_start` from `scan_result`.

The transport also:

- Connects, waits until BlueZ has resolved the services, and chooses the service of the protocol by discovery. Every D-Bus call of a connection attempt gets the time that remains of its timeout, and a failed attempt asks BlueZ to disconnect, which also cancels a pending connection.
- Turns on notifications and delivers each value of the notify characteristic.
- Writes with Write Without Response.
- Calls `connection_lost` when the link drops.

`acaia_linux_now` is a monotonic millisecond clock for the session. The shared library exports only the functions of the public headers.

## Examples

- [`examples/linux-cli/`](examples/linux-cli/): a command-line program for Linux. It scans, lists the scales, connects to the one you choose or name, prints the readings, and sends tare, timer, and status commands from the keyboard. `--watch` scans continuously.
- [`examples/porting/`](examples/porting/): the skeleton of a firmware port, with placeholders where the calls of your Bluetooth stack go. It simulates a scale so that it runs on a desktop.

Build both with `-DACAIA_BUILD_EXAMPLES=ON`. Each has a README.

## Tests

The unit tests need no hardware and no Bluetooth. They run every case of the shared test vectors in [`../protocol/vectors`](../protocol/vectors/), and test the session: the connection sequence and its timing, heartbeats, frames split and combined, the readings of each model, timer spacing and queueing, a lost scale, a clock that wraps around, long gaps between calls, and calls made from inside the callbacks. Run them with `ACAIA_SANITIZE=ON` to have AddressSanitizer check the memory safety of those calls.

With the Linux transport, `acaia_scan_logic_tests` tests the scan list and the scan windows without D-Bus. `-DACAIA_TEST_LINUX_MOCK=ON` adds tests of the transport against a mock of BlueZ on a private D-Bus: scans single and continuous, cancelling, Bluetooth switched off, connection timeouts, notifications, and writes. They need `dbus-daemon` and Python 3 with the `dbus` and `gi` modules (`dbus python3-dbus python3-gi` on Debian and Ubuntu). `tests/check_exports.sh` checks that a shared build exports only the public API.

```sh
cd c
cmake -S . -B build -DACAIA_BUILD_LINUX=OFF -DACAIA_SANITIZE=ON
cmake --build build
ctest --test-dir build --output-on-failure
```

`build/tests/acaia_tests` runs the tests directly and prints each one. Pass part of a test name to run only the tests that contain it.

The vectors are JSON. Rather than parse JSON in C, at run time or with a library added to the repository, the build converts them into C tables with a CMake script ([`tests/generate_vectors.cmake`](tests/generate_vectors.cmake)) that uses CMake's own `string(JSON)`. The tests need no third-party code and read no files, and a change to a vector file rebuilds the tables.
