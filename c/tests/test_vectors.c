/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file test_vectors.c
 * Drives every case of the shared test vectors in `protocol/vectors`.
 */

#include <stdio.h>
#include <string.h>

#include "acaia/acaia.h"
#include "test.h"
#include "vectors.h"

/** The largest number of frames a frames case reports. */
#define MAX_RESULTS 32

/** A frame or rejection reported by the assembler, copied out of the callback. */
typedef struct recorded_frame {
    /** Whether it is a valid frame. */
    bool valid;

    /** The rejection reason. */
    acaia_frame_error error;

    /** The message type. */
    uint8_t type;

    /** The payload length. */
    size_t length;

    /** The payload. */
    uint8_t payload[ACAIA_MAX_PAYLOAD_LENGTH];
} recorded_frame;

/** The frames reported while feeding one case. */
typedef struct frame_log {
    /** The frames. */
    recorded_frame frames[MAX_RESULTS];

    /** The number of frames, which can exceed MAX_RESULTS if too many arrive. */
    size_t count;
} frame_log;

/** Checks every checksum case. */
static void test_checksum_vectors(void)
{
    CHECK(vector_checksum_count > 0u);
    for (size_t index = 0; index < vector_checksum_count; index++) {
        const vector_checksum *const entry = &vector_checksums[index];
        uint8_t checksum[2] = { 0xAA, 0xAA };
        test_context(entry->name);
        CHECK_EQ(acaia_checksum(entry->payload.bytes, entry->payload.length, checksum), ACAIA_OK);
        CHECK(test_bytes_equal(checksum, 2u, entry->checksum, 2u));
    }
}

/**
 * Builds the command of a commands case with the library's builders, chosen by message type.
 *
 * @param entry   The case.
 * @param command Receives the command.
 * @return The result of the builder.
 */
static acaia_result build_command(const vector_command *const entry, acaia_command *const command)
{
    const uint8_t *const payload = entry->payload.bytes;
    switch (entry->type) {
    case 0x00:
        return acaia_command_heartbeat(command);
    case 0x0B:
        return acaia_command_identify(command);
    case 0x0C: {
        const acaia_intervals intervals = { payload[2] * 100u, payload[6] * 100u,
                                            payload[4] * 10000u };
        return acaia_command_notification_request(&intervals, command);
    }
    case 0x04:
        return acaia_command_tare(command);
    case 0x0D:
        return acaia_command_timer((acaia_timer_action)payload[1], payload[0], command);
    case 0x06:
        return acaia_command_status_request(command);
    default:
        return ACAIA_ERR_INVALID_ARGUMENT;
    }
}

/** Checks that every command case is the frame the library builds, and that it fits. */
static void test_command_vectors(void)
{
    CHECK(vector_command_count > 0u);
    for (size_t index = 0; index < vector_command_count; index++) {
        const vector_command *const entry = &vector_commands[index];
        acaia_command command;
        test_context(entry->name);
        CHECK_EQ(build_command(entry, &command), ACAIA_OK);
        CHECK(test_bytes_equal(command.bytes, command.length, entry->frame.bytes,
                               entry->frame.length));
        CHECK(entry->frame.length <= ACAIA_COMMAND_MAX_LENGTH);
        CHECK_EQ(command.bytes[2], entry->type);
    }
}

/**
 * Copies one assembler output into a frame log.
 *
 * @param context The frame log.
 * @param frame   The output.
 */
static void record_frame(void *const context, const acaia_frame *const frame)
{
    frame_log *const log = (frame_log *)context;
    if (log->count < MAX_RESULTS) {
        recorded_frame *const entry = &log->frames[log->count];
        entry->valid = frame->valid;
        entry->error = frame->error;
        entry->type = frame->type;
        entry->length = frame->payload_length;
        if (frame->payload_length > 0u) {
            memcpy(entry->payload, frame->payload, frame->payload_length);
        }
    }
    log->count++;
}

/**
 * Checks one recorded frame against an expected result.
 *
 * @param actual   The recorded frame.
 * @param expected The expected result.
 */
static void check_frame_result(const recorded_frame *const actual,
                               const vector_frame_result *const expected)
{
    if (expected->error != NULL) {
        const acaia_frame_error error = strcmp(expected->error, "checksum") == 0
                                            ? ACAIA_FRAME_ERROR_CHECKSUM
                                            : ACAIA_FRAME_ERROR_LENGTH;
        CHECK(!actual->valid);
        CHECK_EQ(actual->error, error);
        return;
    }
    CHECK(actual->valid);
    CHECK_EQ(actual->type, expected->type);
    CHECK(test_bytes_equal(actual->payload, actual->length, expected->payload.bytes,
                           expected->payload.length));
}

/** Feeds every frames case chunk by chunk and checks what the assembler reports. */
static void test_frame_vectors(void)
{
    static frame_log log;
    CHECK(vector_frame_case_count > 0u);
    for (size_t index = 0; index < vector_frame_case_count; index++) {
        const vector_frames *const entry = &vector_frame_cases[index];
        acaia_assembler assembler;
        test_context(entry->name);
        memset(&log, 0, sizeof(log));
        CHECK_EQ(acaia_assembler_init(&assembler), ACAIA_OK);
        for (size_t chunk = 0; chunk < entry->chunk_count; chunk++) {
            CHECK_EQ(acaia_assembler_feed(&assembler, entry->chunks[chunk].bytes,
                                          entry->chunks[chunk].length, record_frame, &log),
                     ACAIA_OK);
        }
        CHECK_EQ(log.count, entry->result_count);
        for (size_t result = 0; result < entry->result_count && result < log.count; result++) {
            check_frame_result(&log.frames[result], &entry->results[result]);
        }
    }
}

/**
 * Formats a weight as the vectors write it: the signed value with exactly its decimal places.
 *
 * @param weight The weight.
 * @param text   Receives the text.
 * @param size   The size of `text`.
 */
static void format_weight(const acaia_weight *const weight, char *const text, const size_t size)
{
    uint32_t divisor = 1u;
    for (uint8_t place = 0; place < weight->decimal_places; place++) {
        divisor *= 10u;
    }
    const char *const sign = (weight->negative && weight->raw != 0u) ? "-" : "";
    const unsigned long whole = (unsigned long)(weight->raw / divisor);
    const unsigned long fraction = (unsigned long)(weight->raw % divisor);
    if (weight->decimal_places == 0u) {
        (void)snprintf(text, size, "%s%lu", sign, whole);
    } else {
        (void)snprintf(text, size, "%s%lu.%0*lu", sign, whole, (int)weight->decimal_places,
                       fraction);
    }
}

/**
 * Checks one item that the reader returned against the expected item.
 *
 * @param actual   The item read.
 * @param expected The expected item.
 */
static void check_event_item(const acaia_item *const actual,
                             const vector_event_item *const expected)
{
    if (strcmp(expected->kind, "weight") == 0) {
        char text[32];
        CHECK_EQ(actual->kind, ACAIA_ITEM_WEIGHT);
        format_weight(&actual->weight, text, sizeof(text));
        CHECK(strcmp(text, expected->value) == 0);
        CHECK_EQ(actual->weight.raw, expected->raw);
        CHECK_EQ(actual->weight.decimal_places, expected->decimals);
        CHECK_EQ(actual->weight.unit,
                 strcmp(expected->unit, "oz") == 0 ? ACAIA_UNIT_OUNCES : ACAIA_UNIT_GRAMS);
        CHECK_EQ(actual->weight.stable, expected->stable);
        CHECK_EQ(actual->weight.negative, expected->negative);
    } else if (strcmp(expected->kind, "timer") == 0) {
        CHECK_EQ(actual->kind, ACAIA_ITEM_TIMER);
        CHECK_EQ(actual->timer.minutes, expected->minutes);
        CHECK_EQ(actual->timer.seconds, expected->seconds);
        CHECK_EQ(actual->timer.tenths, expected->tenths);
        CHECK_EQ(actual->timer.has_state, expected->state != NULL);
        if (expected->state != NULL) {
            const acaia_timer_state state =
                strcmp(expected->state, "ready") == 0     ? ACAIA_TIMER_STATE_READY
                : strcmp(expected->state, "running") == 0 ? ACAIA_TIMER_STATE_RUNNING
                                                          : ACAIA_TIMER_STATE_STOPPED;
            CHECK_EQ(actual->timer.state, state);
        }
    } else {
        CHECK_EQ(actual->kind, ACAIA_ITEM_BATTERY);
        CHECK_EQ(actual->battery_percent, expected->percent);
    }
}

/** Reads every events case and checks its items. */
static void test_event_vectors(void)
{
    CHECK(vector_event_case_count > 0u);
    for (size_t index = 0; index < vector_event_case_count; index++) {
        const vector_events *const entry = &vector_event_cases[index];
        acaia_item_reader reader;
        acaia_item item;
        size_t count = 0;
        test_context(entry->name);
        CHECK_EQ(acaia_item_reader_init(&reader, entry->payload.bytes, entry->payload.length,
                                        entry->timer_length),
                 ACAIA_OK);
        while (acaia_item_reader_next(&reader, &item)) {
            if (count < entry->item_count) {
                check_event_item(&item, &entry->items[count]);
            }
            count++;
        }
        CHECK_EQ(count, entry->item_count);
        CHECK(!acaia_item_reader_next(&reader, &item));
    }
}

/** Reads every status case. */
static void test_status_vectors(void)
{
    CHECK(vector_status_case_count > 0u);
    for (size_t index = 0; index < vector_status_case_count; index++) {
        const vector_status *const entry = &vector_status_cases[index];
        const size_t unit_index = entry->unit_offset == 0u ? ACAIA_NO_UNIT_INDEX
                                                           : (size_t)entry->unit_offset;
        acaia_status status;
        test_context(entry->name);
        const bool parsed =
            acaia_status_parse(entry->payload.bytes, entry->payload.length, unit_index, &status);
        CHECK_EQ(parsed, entry->has_battery);
        if (!parsed) {
            continue;
        }
        CHECK_EQ(status.battery_percent, entry->battery);
        CHECK_EQ(status.has_unit, entry->unit != NULL);
        if (entry->unit != NULL) {
            CHECK_EQ(status.unit,
                     strcmp(entry->unit, "oz") == 0 ? ACAIA_UNIT_OUNCES : ACAIA_UNIT_GRAMS);
        }
    }
}

/**
 * The model id the vectors use for a model.
 *
 * @param model A model.
 * @return The id, or NULL for `ACAIA_MODEL_NONE`.
 */
static const char *model_id(const acaia_model model)
{
    static const char *const ids[] = { NULL,    "cinco", "cosmo",          "lunar",
                                       "onyx",  "other", "pearl",          "pearl_or_lunar",
                                       "pearl_s", "pyxis", "pyxis_2",      "umbra" };
    return ids[model];
}

/** Identifies the model, the heartbeat, and the timer of every name in the models cases. */
static void test_model_vectors(void)
{
    CHECK(vector_model_count > 0u);
    for (size_t index = 0; index < vector_model_count; index++) {
        const vector_model *const entry = &vector_models[index];
        test_context(entry->name);
        const char *const id = model_id(acaia_model_from_name(entry->name, entry->name_length));
        CHECK((id == NULL && entry->model == NULL) ||
              (id != NULL && entry->model != NULL && strcmp(id, entry->model) == 0));
        CHECK_EQ(acaia_name_needs_heartbeat(entry->name, entry->name_length), entry->heartbeat);
        CHECK_EQ(acaia_model_has_timer(acaia_model_from_name(entry->name, entry->name_length)),
                 entry->timer);
    }
}

const test_case vector_tests[] = {
    { "checksum", test_checksum_vectors }, { "commands", test_command_vectors },
    { "frames", test_frame_vectors },     { "events", test_event_vectors },
    { "status", test_status_vectors },    { "models", test_model_vectors },
};

const size_t vector_test_count = sizeof(vector_tests) / sizeof(vector_tests[0]);
