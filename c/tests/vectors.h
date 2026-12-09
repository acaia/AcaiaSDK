/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file vectors.h
 * The shared test vectors, the JSON files in `protocol/vectors`, as C tables.
 *
 * `generate_vectors.cmake` writes the tables at build time from the JSON files, so the tests
 * parse no JSON and read no files at run time. The field meanings are those of
 * `protocol/vectors/README.md`.
 */

#ifndef ACAIA_TEST_VECTORS_H
#define ACAIA_TEST_VECTORS_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

/** A byte string. `bytes` is NULL when `length` is 0. */
typedef struct vector_bytes {
    /** The bytes. */
    const uint8_t *bytes;

    /** The number of bytes. */
    size_t length;
} vector_bytes;

/** A case of `checksum.json`. */
typedef struct vector_checksum {
    /** The case name. */
    const char *name;

    /** The payload. */
    vector_bytes payload;

    /** The expected checksum. */
    uint8_t checksum[2];
} vector_checksum;

/** A case of `commands.json`. */
typedef struct vector_command {
    /** The case name. */
    const char *name;

    /** The message type. */
    uint8_t type;

    /** The payload. */
    vector_bytes payload;

    /** The complete frame. */
    vector_bytes frame;
} vector_command;

/** One expected result of a `frames.json` case. */
typedef struct vector_frame_result {
    /** "checksum" or "length" for an error, NULL for a frame. */
    const char *error;

    /** The message type of a frame. */
    uint8_t type;

    /** The payload of a frame. */
    vector_bytes payload;
} vector_frame_result;

/** A case of `frames.json`. */
typedef struct vector_frames {
    /** The case name. */
    const char *name;

    /** The notification values, in order. */
    const vector_bytes *chunks;

    /** The number of chunks. */
    size_t chunk_count;

    /** The expected results, in order. NULL when there are none. */
    const vector_frame_result *results;

    /** The number of results. */
    size_t result_count;
} vector_frames;

/** One expected item of an `events.json` case. */
typedef struct vector_event_item {
    /** "weight", "timer", or "battery". */
    const char *kind;

    /** Weight: the signed value as a decimal string. */
    const char *value;

    /** Weight: the unsigned raw value. */
    uint32_t raw;

    /** Weight: the decimal places. */
    uint8_t decimals;

    /** Weight: "g" or "oz". */
    const char *unit;

    /** Weight: whether it is stable. */
    bool stable;

    /** Weight: whether it is negative. */
    bool negative;

    /** Timer: minutes. */
    uint8_t minutes;

    /** Timer: seconds. */
    uint8_t seconds;

    /** Timer: tenths. */
    uint8_t tenths;

    /** Timer: "ready", "running", or "stopped", or NULL for no state. */
    const char *state;

    /** Battery: the percentage. */
    uint8_t percent;
} vector_event_item;

/** A case of `events.json`. */
typedef struct vector_events {
    /** The case name. */
    const char *name;

    /** The payload of the event message. */
    vector_bytes payload;

    /** The length of the timer item: 3 or 4. */
    uint8_t timer_length;

    /** The expected items. NULL when there are none. */
    const vector_event_item *items;

    /** The number of items. */
    size_t item_count;
} vector_events;

/** A case of `status.json`. */
typedef struct vector_status {
    /** The case name. */
    const char *name;

    /** The payload of the status message. */
    vector_bytes payload;

    /** Whether the payload holds a battery level. */
    bool has_battery;

    /** The battery level. */
    uint8_t battery;

    /** The offset of the unit byte, or 0 when the case gives none. */
    uint8_t unit_offset;

    /** "g" or "oz", or NULL when the payload holds no unit. */
    const char *unit;
} vector_status;

/** A case of `models.json`. */
typedef struct vector_model {
    /** The advertised name bytes (UTF-8). */
    const char *name;

    /** The number of bytes in `name`. */
    size_t name_length;

    /** The model id, such as "pearl_s", or NULL when the name identifies no scale. */
    const char *model;

    /** Whether the scale gets the heartbeat. */
    bool heartbeat;

    /** Whether the scale gets timer commands. */
    bool timer;
} vector_model;

/** The cases of `checksum.json`. */
extern const vector_checksum vector_checksums[];
/** The number of cases in `vector_checksums`. */
extern const size_t vector_checksum_count;

/** The cases of `commands.json`. */
extern const vector_command vector_commands[];
/** The number of cases in `vector_commands`. */
extern const size_t vector_command_count;

/** The cases of `frames.json`. */
extern const vector_frames vector_frame_cases[];
/** The number of cases in `vector_frame_cases`. */
extern const size_t vector_frame_case_count;

/** The cases of `events.json`. */
extern const vector_events vector_event_cases[];
/** The number of cases in `vector_event_cases`. */
extern const size_t vector_event_case_count;

/** The cases of `status.json`. */
extern const vector_status vector_status_cases[];
/** The number of cases in `vector_status_cases`. */
extern const size_t vector_status_case_count;

/** The cases of `models.json`. */
extern const vector_model vector_models[];
/** The number of cases in `vector_models`. */
extern const size_t vector_model_count;

#endif /* ACAIA_TEST_VECTORS_H */
