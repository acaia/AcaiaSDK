/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file test_protocol.c
 * Tests of the building blocks beyond the shared vectors: interval rounding, argument checks,
 * large frames, reading helpers, and result strings.
 */

#include <string.h>

#include "acaia/acaia.h"
#include "test.h"

/** Counts the frames an assembler reports. */
typedef struct frame_counter {
    /** The number of valid frames. */
    size_t frames;

    /** The number of rejections. */
    size_t rejections;

    /** The payload length of the last valid frame. */
    size_t last_length;
} frame_counter;

/**
 * Counts one assembler output.
 *
 * @param context The counter.
 * @param frame   The output.
 */
static void count_frame(void *const context, const acaia_frame *const frame)
{
    frame_counter *const counter = (frame_counter *)context;
    if (frame->valid) {
        counter->frames++;
        counter->last_length = frame->payload_length;
    } else {
        counter->rejections++;
    }
}

/**
 * The interval bytes of a notification request for intervals in milliseconds.
 *
 * @param weight  The weight interval.
 * @param timer   The timer interval.
 * @param battery The battery interval.
 * @param bytes   Receives the weight, battery, and timer bytes.
 */
static void interval_bytes(const uint32_t weight, const uint32_t timer, const uint32_t battery,
                           uint8_t bytes[3])
{
    const acaia_intervals intervals = { weight, timer, battery };
    acaia_command command;
    memset(&command, 0, sizeof(command));
    CHECK_EQ(acaia_command_notification_request(&intervals, &command), ACAIA_OK);
    bytes[0] = command.bytes[5];
    bytes[1] = command.bytes[7];
    bytes[2] = command.bytes[9];
}

/** Intervals are rounded to their unit and kept between 1 and 255 units. */
static void test_interval_rounding(void)
{
    uint8_t bytes[3];
    interval_bytes(100u, 500u, 20000u, bytes);
    CHECK(bytes[0] == 1u && bytes[1] == 2u && bytes[2] == 5u);
    interval_bytes(0u, 0u, 0u, bytes);
    CHECK(bytes[0] == 1u && bytes[1] == 1u && bytes[2] == 1u);
    interval_bytes(149u, 150u, 14999u, bytes);
    CHECK(bytes[0] == 1u && bytes[1] == 1u && bytes[2] == 2u);
    interval_bytes(25500u, 25549u, 2550000u, bytes);
    CHECK(bytes[0] == 255u && bytes[1] == 255u && bytes[2] == 255u);
    interval_bytes(0xFFFFFFFFu, 30000u, 0xFFFFFFFFu, bytes);
    CHECK(bytes[0] == 255u && bytes[1] == 255u && bytes[2] == 255u);
}

/** Every builder refuses a NULL output and the timer builder an unknown action. */
static void test_builder_arguments(void)
{
    const acaia_intervals intervals = ACAIA_INTERVALS_STANDARD;
    acaia_command command;
    uint8_t checksum[2];
    CHECK_EQ(acaia_command_heartbeat(NULL), ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_command_identify(NULL), ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_command_tare(NULL), ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_command_status_request(NULL), ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_command_notification_request(NULL, &command), ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_command_notification_request(&intervals, NULL), ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_command_timer(ACAIA_TIMER_START, 0u, NULL), ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_command_timer((acaia_timer_action)3, 0u, &command), ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_checksum(NULL, 1u, checksum), ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_checksum(NULL, 0u, NULL), ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_checksum(NULL, 0u, checksum), ACAIA_OK);
    CHECK(checksum[0] == 0u && checksum[1] == 0u);
    CHECK_EQ(acaia_command_tare(&command), ACAIA_OK);
    CHECK_EQ(command.kind, ACAIA_COMMAND_TARE);
}

/** The longest frame a scale can send is assembled, also one byte at a time. */
static void test_longest_frame(void)
{
    static uint8_t stream[ACAIA_ASSEMBLER_CAPACITY + 8u];
    acaia_assembler assembler;
    frame_counter counter = { 0u, 0u, 0u };
    stream[0] = 0x00; /* A stray byte before the header. */
    stream[1] = ACAIA_HEADER_0;
    stream[2] = ACAIA_HEADER_1;
    stream[3] = 0x08;
    stream[4] = 0xFF;
    for (size_t index = 5u; index < 4u + ACAIA_MAX_PAYLOAD_LENGTH; index++) {
        stream[index] = (uint8_t)index;
    }
    CHECK_EQ(acaia_checksum(&stream[4], ACAIA_MAX_PAYLOAD_LENGTH,
                            &stream[4u + ACAIA_MAX_PAYLOAD_LENGTH]),
             ACAIA_OK);
    const size_t total = 6u + ACAIA_MAX_PAYLOAD_LENGTH;
    CHECK_EQ(acaia_assembler_init(&assembler), ACAIA_OK);
    CHECK_EQ(acaia_assembler_feed(&assembler, stream, total, count_frame, &counter), ACAIA_OK);
    for (size_t index = 0; index < total; index++) {
        CHECK_EQ(acaia_assembler_feed(&assembler, &stream[index], 1u, count_frame, &counter),
                 ACAIA_OK);
    }
    CHECK_EQ(counter.frames, 2u);
    CHECK_EQ(counter.rejections, 0u);
    CHECK_EQ(counter.last_length, ACAIA_MAX_PAYLOAD_LENGTH);
}

/** More bytes than the assembler holds, in one call, are all examined. */
static void test_long_notification(void)
{
    static uint8_t stream[4u * ACAIA_ASSEMBLER_CAPACITY];
    static const uint8_t frame[] = { 0xEF, 0xDD, 0x0C, 0x03, 0x06, 0x55, 0x58, 0x06 };
    acaia_assembler assembler;
    frame_counter counter = { 0u, 0u, 0u };
    memset(stream, 0x11, sizeof(stream));
    size_t frames = 0;
    for (size_t at = 0; at + sizeof(frame) <= sizeof(stream); at += 3u * sizeof(frame)) {
        memcpy(&stream[at], frame, sizeof(frame));
        frames++;
    }
    CHECK_EQ(acaia_assembler_init(&assembler), ACAIA_OK);
    CHECK_EQ(acaia_assembler_feed(&assembler, stream, sizeof(stream), count_frame, &counter),
             ACAIA_OK);
    CHECK_EQ(counter.frames, frames);
    CHECK_EQ(counter.rejections, 0u);
}

/** The assembler refuses NULL arguments. */
static void test_assembler_arguments(void)
{
    acaia_assembler assembler;
    frame_counter counter = { 0u, 0u, 0u };
    const uint8_t byte = 0xEF;
    CHECK_EQ(acaia_assembler_init(NULL), ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_assembler_init(&assembler), ACAIA_OK);
    CHECK_EQ(acaia_assembler_feed(NULL, &byte, 1u, count_frame, &counter),
             ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_assembler_feed(&assembler, NULL, 1u, count_frame, &counter),
             ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_assembler_feed(&assembler, &byte, 1u, NULL, &counter),
             ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_assembler_feed(&assembler, NULL, 0u, count_frame, &counter), ACAIA_OK);
}

/** The item reader and the status parser refuse NULL arguments and other timer lengths. */
static void test_reader_arguments(void)
{
    static const uint8_t payload[] = { 0x03, 0x06, 0x55 };
    acaia_item_reader reader;
    acaia_item item;
    acaia_status status;
    CHECK_EQ(acaia_item_reader_init(NULL, payload, 3u, 3u), ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_item_reader_init(&reader, NULL, 3u, 3u), ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_item_reader_init(&reader, payload, 3u, 5u), ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_item_reader_init(&reader, NULL, 0u, 3u), ACAIA_OK);
    CHECK(!acaia_item_reader_next(&reader, &item));
    CHECK_EQ(acaia_item_reader_init(&reader, payload, 3u, 4u), ACAIA_OK);
    CHECK(!acaia_item_reader_next(NULL, &item));
    CHECK(!acaia_item_reader_next(&reader, NULL));
    CHECK(acaia_item_reader_next(&reader, &item));
    CHECK(!acaia_status_parse(NULL, 3u, 2u, &status));
    CHECK(!acaia_status_parse(payload, 3u, 2u, NULL));
}

/** A length byte longer than the payload limits the items to the payload. */
static void test_length_byte_beyond_payload(void)
{
    static const uint8_t payload[] = { 0x20, 0x06, 0x55, 0x06 };
    acaia_item_reader reader;
    acaia_item item;
    CHECK_EQ(acaia_item_reader_init(&reader, payload, sizeof(payload), 3u), ACAIA_OK);
    CHECK(acaia_item_reader_next(&reader, &item));
    CHECK_EQ(item.battery_percent, 0x55u);
    CHECK(!acaia_item_reader_next(&reader, &item));
}

/** A state byte the protocol does not define leaves the state unknown. */
static void test_unknown_timer_state(void)
{
    static const uint8_t payload[] = { 0x06, 0x07, 0x00, 0x01, 0x02, 0x09 };
    acaia_item_reader reader;
    acaia_item item;
    CHECK_EQ(acaia_item_reader_init(&reader, payload, sizeof(payload), 4u), ACAIA_OK);
    CHECK(acaia_item_reader_next(&reader, &item));
    CHECK_EQ(item.kind, ACAIA_ITEM_TIMER);
    CHECK(!item.timer.has_state);
    CHECK_EQ(acaia_timer_elapsed_tenths(&item.timer), 12u);
}

/** The reading helpers compute the value and the elapsed time. */
static void test_reading_helpers(void)
{
    acaia_weight weight = { 1263u, 1u, ACAIA_UNIT_GRAMS, true, false };
    const acaia_timer timer = { 2u, 3u, 4u, false, ACAIA_TIMER_STATE_READY };
    CHECK(acaia_weight_value(&weight) > 126.29 && acaia_weight_value(&weight) < 126.31);
    weight.negative = true;
    CHECK(acaia_weight_value(&weight) < -126.29 && acaia_weight_value(&weight) > -126.31);
    weight.raw = 0u;
    CHECK(acaia_weight_value(&weight) == 0.0);
    CHECK(acaia_weight_value(NULL) == 0.0);
    CHECK_EQ(acaia_timer_elapsed_tenths(&timer), 1234u);
    CHECK_EQ(acaia_timer_elapsed_tenths(NULL), 0u);
}

/** Every result has a description. */
static void test_result_strings(void)
{
    for (int value = 0; value <= 7; value++) {
        const char *const text = acaia_result_string((acaia_result)value);
        CHECK(text != NULL && text[0] != '\0');
    }
    CHECK(strcmp(acaia_result_string((acaia_result)7), "Unknown result.") == 0);
}

/** The version macros agree with each other. */
static void test_version(void)
{
    CHECK_EQ(ACAIA_VERSION_NUMBER,
             ACAIA_VERSION_MAJOR * 10000 + ACAIA_VERSION_MINOR * 100 + ACAIA_VERSION_PATCH);
    CHECK(strlen(ACAIA_VERSION_STRING) >= 5u);
}

const test_case protocol_tests[] = {
    { "interval_rounding", test_interval_rounding },
    { "builder_arguments", test_builder_arguments },
    { "longest_frame", test_longest_frame },
    { "long_notification", test_long_notification },
    { "assembler_arguments", test_assembler_arguments },
    { "reader_arguments", test_reader_arguments },
    { "length_byte_beyond_payload", test_length_byte_beyond_payload },
    { "unknown_timer_state", test_unknown_timer_state },
    { "reading_helpers", test_reading_helpers },
    { "result_strings", test_result_strings },
    { "version", test_version },
};

const size_t protocol_test_count = sizeof(protocol_tests) / sizeof(protocol_tests[0]);
