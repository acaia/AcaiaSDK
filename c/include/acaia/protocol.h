/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file protocol.h
 * The building blocks of the Acaia Open Protocol: checksum, command frames, frame reception,
 * event items, and status messages.
 *
 * Most applications use the session (session.h), which combines these. They are public for
 * tests and for applications that implement their own connection logic.
 */

#ifndef ACAIA_PROTOCOL_H
#define ACAIA_PROTOCOL_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "acaia/common.h"

#ifdef __cplusplus
extern "C" {
#endif

/* ------------------------------------------------------------------------------------------ */
/* Frames and checksum (section 3)                                                            */
/* ------------------------------------------------------------------------------------------ */

/** The first byte of every frame header. */
#define ACAIA_HEADER_0 0xEFu

/** The second byte of every frame header. */
#define ACAIA_HEADER_1 0xDDu

/** The longest command frame in bytes: the identify command. Every command fits in one write. */
#define ACAIA_COMMAND_MAX_LENGTH 20

/** The longest payload a received frame can have: the length byte holds at most 255. */
#define ACAIA_MAX_PAYLOAD_LENGTH 255

/**
 * Computes the checksum of a frame payload.
 *
 * The first byte is the sum of the payload bytes at even indices, the second the sum of those at
 * odd indices, both modulo 256. An empty payload has the checksum `00 00`.
 *
 * @param payload  The payload bytes. May be NULL when `length` is 0.
 * @param length   The number of payload bytes.
 * @param checksum Receives the two checksum bytes.
 * @return `ACAIA_OK`, or `ACAIA_ERR_INVALID_ARGUMENT` when a required pointer is NULL.
 */
acaia_result acaia_checksum(const uint8_t *payload, size_t length, uint8_t checksum[2]);

/* ------------------------------------------------------------------------------------------ */
/* Commands (section 5)                                                                       */
/* ------------------------------------------------------------------------------------------ */

/** What a command does. */
typedef enum acaia_command_kind {
    /** Tells the original Pearl that the application is still connected. */
    ACAIA_COMMAND_HEARTBEAT = 0,

    /** Identifies the application to the scale. */
    ACAIA_COMMAND_IDENTIFY = 1,

    /** Asks for event messages at given intervals. */
    ACAIA_COMMAND_NOTIFICATION_REQUEST = 2,

    /** Sets the current weight as zero. */
    ACAIA_COMMAND_TARE = 3,

    /** Starts, stops, or resets the timer. */
    ACAIA_COMMAND_TIMER = 4,

    /** Asks the scale for a status message. */
    ACAIA_COMMAND_STATUS_REQUEST = 5
} acaia_command_kind;

/** A complete command frame, ready to write to the write characteristic without response. */
typedef struct acaia_command {
    /** What the command does. */
    acaia_command_kind kind;

    /** The number of valid bytes in `bytes`. */
    uint8_t length;

    /** The frame: header, message type, payload, and checksum. */
    uint8_t bytes[ACAIA_COMMAND_MAX_LENGTH];
} acaia_command;

/** What a timer command asks the timer to do. The values are those of the protocol. */
typedef enum acaia_timer_action {
    /** Start counting. On Onyx and Pyxis2, only from the ready state. */
    ACAIA_TIMER_START = 0,

    /** Return to zero and to the ready state. */
    ACAIA_TIMER_RESET = 1,

    /** Stop counting and keep the value. */
    ACAIA_TIMER_STOP = 2
} acaia_timer_action;

/**
 * How often the scale is asked to report, in milliseconds. See section 5.3 of the Acaia Open
 * Protocol.
 *
 * Each value is rounded to the unit of the protocol (100 ms for the weight and the timer, 10 s
 * for the battery) and kept between 1 and 255 units: 100 ms to 25.5 s for the weight and the
 * timer, 10 s to 2550 s for the battery.
 */
typedef struct acaia_intervals {
    /** The time between two weight items. */
    uint32_t weight_ms;

    /** The time between two timer items. */
    uint32_t timer_ms;

    /** The time between two battery items. */
    uint32_t battery_ms;
} acaia_intervals;

/** The intervals a session starts with when given none: 100 ms, 500 ms, and 20 s. */
#define ACAIA_INTERVALS_STANDARD { 100u, 500u, 20000u }

/**
 * Builds the heartbeat command.
 *
 * @param command Receives the frame.
 * @return `ACAIA_OK`, or `ACAIA_ERR_INVALID_ARGUMENT` when `command` is NULL.
 */
acaia_result acaia_command_heartbeat(acaia_command *command);

/**
 * Builds the identify command.
 *
 * @param command Receives the frame.
 * @return `ACAIA_OK`, or `ACAIA_ERR_INVALID_ARGUMENT` when `command` is NULL.
 */
acaia_result acaia_command_identify(acaia_command *command);

/**
 * Builds the notification request for the given intervals.
 *
 * @param intervals The intervals. Values are rounded and kept in range (see `acaia_intervals`).
 * @param command   Receives the frame.
 * @return `ACAIA_OK`, or `ACAIA_ERR_INVALID_ARGUMENT` when a pointer is NULL.
 */
acaia_result acaia_command_notification_request(const acaia_intervals *intervals,
                                                acaia_command *command);

/**
 * Builds the tare command.
 *
 * @param command Receives the frame.
 * @return `ACAIA_OK`, or `ACAIA_ERR_INVALID_ARGUMENT` when `command` is NULL.
 */
acaia_result acaia_command_tare(acaia_command *command);

/**
 * Builds a timer command.
 *
 * Applications that use a session call `acaia_session_timer` instead, which keeps the counter,
 * refuses scales without a timer, and spaces the commands.
 *
 * @param action  What the timer is to do.
 * @param counter The first payload byte: 0 for the first timer command of a connection, then one
 *                more for each, wrapping from 255 to 0.
 * @param command Receives the frame.
 * @return `ACAIA_OK`, or `ACAIA_ERR_INVALID_ARGUMENT` when `command` is NULL or `action` is
 *         not an `acaia_timer_action`.
 */
acaia_result acaia_command_timer(acaia_timer_action action, uint8_t counter,
                                 acaia_command *command);

/**
 * Builds the status request command.
 *
 * @param command Receives the frame.
 * @return `ACAIA_OK`, or `ACAIA_ERR_INVALID_ARGUMENT` when `command` is NULL.
 */
acaia_result acaia_command_status_request(acaia_command *command);

/* ------------------------------------------------------------------------------------------ */
/* Receiving frames (section 3.2)                                                             */
/* ------------------------------------------------------------------------------------------ */

/** The number of bytes the frame assembler holds: the longest frame a scale can send. */
#define ACAIA_ASSEMBLER_CAPACITY (5 + ACAIA_MAX_PAYLOAD_LENGTH)

/** Why a candidate frame was rejected. */
typedef enum acaia_frame_error {
    /** The checksum bytes do not match the payload. */
    ACAIA_FRAME_ERROR_CHECKSUM = 1,

    /** The length byte is zero. */
    ACAIA_FRAME_ERROR_LENGTH = 2
} acaia_frame_error;

/** One thing the assembler reports: a valid frame, or a rejected candidate. */
typedef struct acaia_frame {
    /** true for a valid frame, false for a rejected one. */
    bool valid;

    /** Why the candidate was rejected. Meaningful only when `valid` is false. */
    acaia_frame_error error;

    /** The message type. Meaningful only when `valid` is true. */
    uint8_t type;

    /** The payload length. 0 when `valid` is false. */
    size_t payload_length;

    /** The payload. Valid only during the callback: copy what you keep. */
    const uint8_t *payload;
} acaia_frame;

/**
 * Receives each frame the assembler finds.
 *
 * @param context The context given to `acaia_assembler_feed`.
 * @param frame   The frame or the rejection. Valid only during the call.
 */
typedef void (*acaia_frame_fn)(void *context, const acaia_frame *frame);

/**
 * Finds frames in the stream of notification values. Allocate it anywhere and initialise it with
 * `acaia_assembler_init`. The fields are private.
 */
typedef struct acaia_assembler {
    /** The bytes that do not form a complete frame yet. Private. */
    uint8_t buffer[ACAIA_ASSEMBLER_CAPACITY];

    /** The number of bytes in `buffer`. Private. */
    size_t count;
} acaia_assembler;

/**
 * Empties an assembler. The memory need not be initialised beforehand.
 *
 * It may be called from inside the `on_frame` callback of `acaia_assembler_feed` on the same
 * assembler, to start over: the bytes the assembler holds after the frame being reported are
 * dropped. The feed call then goes on with those of its own bytes that it has not taken in yet:
 * none, unless it was given more than `ACAIA_ASSEMBLER_CAPACITY` bytes.
 *
 * @param assembler The assembler.
 * @return `ACAIA_OK`, or `ACAIA_ERR_INVALID_ARGUMENT` when `assembler` is NULL.
 */
acaia_result acaia_assembler_init(acaia_assembler *assembler);

/**
 * Adds received bytes and reports every frame and rejection they complete, in order.
 *
 * A frame can span several calls, and one call can complete several frames. Each frame is
 * removed from the assembler before it is reported, so the callback may call
 * `acaia_assembler_init` or `acaia_assembler_feed` on the same assembler. A nested feed reports
 * the frames it completes from inside that call, still in order.
 *
 * @param assembler The assembler.
 * @param bytes     The value of one notification. May be NULL when `length` is 0.
 * @param length    The number of bytes.
 * @param on_frame  Called once for each frame and each rejection.
 * @param context   Passed to `on_frame`.
 * @return `ACAIA_OK`, or `ACAIA_ERR_INVALID_ARGUMENT` when a required pointer is NULL.
 */
acaia_result acaia_assembler_feed(acaia_assembler *assembler, const uint8_t *bytes,
                                  size_t length, acaia_frame_fn on_frame, void *context);

/* ------------------------------------------------------------------------------------------ */
/* Readings (section 6)                                                                       */
/* ------------------------------------------------------------------------------------------ */

/** The unit of a weight. */
typedef enum acaia_unit {
    /** Grams. */
    ACAIA_UNIT_GRAMS = 0,

    /** Ounces. */
    ACAIA_UNIT_OUNCES = 1
} acaia_unit;

/** The state of the timer. The values are those of the protocol. */
typedef enum acaia_timer_state {
    /** At zero and not counting. */
    ACAIA_TIMER_STATE_READY = 0,

    /** Counting. */
    ACAIA_TIMER_STATE_RUNNING = 1,

    /** Not counting, and keeping its value. */
    ACAIA_TIMER_STATE_STOPPED = 2
} acaia_timer_state;

/** The largest number of decimal places a valid weight item can have. */
#define ACAIA_MAX_DECIMAL_PLACES 5

/**
 * A weight. The weight is `raw / 10^decimal_places`, negated when `negative` is true.
 * See section 6.2 of the Acaia Open Protocol.
 */
typedef struct acaia_weight {
    /** The unsigned value the scale sent. */
    uint32_t raw;

    /** The number of decimal places in `raw`, 0 to 5. */
    uint8_t decimal_places;

    /** The unit: ounces for 3 or more decimal places, grams otherwise. */
    acaia_unit unit;

    /** Whether the weight has settled. */
    bool stable;

    /** Whether the scale flagged the weight as negative. A zero weight is still zero. */
    bool negative;
} acaia_weight;

/**
 * The weight as a floating-point number in its unit. Applications that avoid floating point use
 * the fields of `acaia_weight` directly.
 *
 * @param weight The weight.
 * @return The signed value, or 0 when `weight` is NULL.
 */
double acaia_weight_value(const acaia_weight *weight);

/** A timer reading. See section 6.3 of the Acaia Open Protocol. */
typedef struct acaia_timer {
    /** Whole minutes. */
    uint8_t minutes;

    /** Seconds within the minute. */
    uint8_t seconds;

    /** Tenths of a second within the second. */
    uint8_t tenths;

    /** Whether `state` is known. Only Onyx sends it, and Pyxis2 gives it in timer messages. */
    bool has_state;

    /** The state. Meaningful only when `has_state` is true. */
    acaia_timer_state state;
} acaia_timer;

/**
 * The elapsed time of a timer reading in tenths of a second.
 *
 * @param timer The reading.
 * @return (minutes * 60 + seconds) * 10 + tenths, or 0 when `timer` is NULL.
 */
uint32_t acaia_timer_elapsed_tenths(const acaia_timer *timer);

/** What a status message reports. See section 6.5 of the Acaia Open Protocol. */
typedef struct acaia_status {
    /** The battery level in percent. */
    uint8_t battery_percent;

    /** Whether `unit` is known: false when the model does not report it, or the payload is short. */
    bool has_unit;

    /** The unit the scale is set to. Meaningful only when `has_unit` is true. */
    acaia_unit unit;
} acaia_status;

/** The kind of an event item. */
typedef enum acaia_item_kind {
    /** A weight item. */
    ACAIA_ITEM_WEIGHT = 0,

    /** A battery item. */
    ACAIA_ITEM_BATTERY = 1,

    /** A timer item. */
    ACAIA_ITEM_TIMER = 2
} acaia_item_kind;

/** One item of an event message that carries a reading. */
typedef struct acaia_item {
    /** Which of the fields below holds the reading. */
    acaia_item_kind kind;

    /** The weight, for `ACAIA_ITEM_WEIGHT`. */
    acaia_weight weight;

    /** The timer, for `ACAIA_ITEM_TIMER`. */
    acaia_timer timer;

    /** The battery level in percent, for `ACAIA_ITEM_BATTERY`. */
    uint8_t battery_percent;
} acaia_item;

/**
 * Reads the items of an event message (type `0C`) one at a time. The fields are private.
 *
 * Key and acknowledgement items are passed over. Reading stops at the first item whose id is not
 * known, whose data is incomplete, or whose content is not valid. See section 6.1.
 */
typedef struct acaia_item_reader {
    /** The payload. Private. */
    const uint8_t *payload;

    /** The index of the next byte to read. Private. */
    size_t position;

    /** The index after the last byte of the items. Private. */
    size_t end;

    /** The length of the timer item: 3 or 4. Private. */
    uint8_t timer_length;
} acaia_item_reader;

/**
 * Prepares to read the items of an event message.
 *
 * @param reader       The reader.
 * @param payload      The payload, beginning with its length byte. Must stay valid while reading.
 *                     May be NULL when `length` is 0.
 * @param length       The number of bytes in `payload`.
 * @param timer_length The length of the timer item for the model in use: 3 or 4.
 * @return `ACAIA_OK`, or `ACAIA_ERR_INVALID_ARGUMENT` for a NULL pointer or another timer length.
 */
acaia_result acaia_item_reader_init(acaia_item_reader *reader, const uint8_t *payload,
                                    size_t length, uint8_t timer_length);

/**
 * Reads the next item that carries a reading.
 *
 * @param reader The reader.
 * @param item   Receives the item.
 * @return true when an item was read, false when there are no more (or a pointer is NULL).
 */
bool acaia_item_reader_next(acaia_item_reader *reader, acaia_item *item);

/** The value of `unit_index` for a model that does not report the unit in its status message. */
#define ACAIA_NO_UNIT_INDEX 0

/**
 * Reads a status message (type `08`).
 *
 * @param payload    The payload, beginning with its length byte. May be NULL when `length` is 0.
 * @param length     The number of bytes in `payload`.
 * @param unit_index The offset of the unit byte for the model in use, 2 or 4, or
 *                   `ACAIA_NO_UNIT_INDEX` for a model that does not report the unit.
 * @param status     Receives the reading.
 * @return true when the payload holds a battery level, false when it is too short (or a
 *         pointer is NULL).
 */
bool acaia_status_parse(const uint8_t *payload, size_t length, size_t unit_index,
                        acaia_status *status);

#ifdef __cplusplus
}
#endif

#endif /* ACAIA_PROTOCOL_H */
