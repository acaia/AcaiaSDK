/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file test_session.c
 * Tests of the session core with injected time: the connection sequence, heartbeats, liveness,
 * readings, and errors.
 */

#include <string.h>

#include "support.h"
#include "test.h"

/** The recorder shared by the tests of this file. */
static recorder log_;

/** The session shared by the tests of this file. */
static acaia_session session_;

/**
 * Starts the shared session at time 0 and clears the recorder.
 *
 * @param model     The model.
 * @param heartbeat Whether the scale gets the heartbeat.
 */
static void start_session(const acaia_model model, const bool heartbeat)
{
    const acaia_effect_sink sink = recorder_sink(&log_);
    recorder_clear(&log_);
    CHECK_EQ(acaia_session_init(&session_, model, heartbeat, NULL), ACAIA_OK);
    CHECK_EQ(acaia_session_start(&session_, 0u, &sink), ACAIA_OK);
}

/**
 * Advances the shared session after clearing the recorder.
 *
 * @param now The time.
 */
static void advance(const acaia_time_ms now)
{
    const acaia_effect_sink sink = recorder_sink(&log_);
    recorder_clear(&log_);
    CHECK_EQ(acaia_session_advance(&session_, now, &sink), ACAIA_OK);
}

/**
 * Feeds a frame to the shared session after clearing the recorder.
 *
 * @param frame The frame.
 * @param now   The time.
 */
static void receive(const test_frame frame, const acaia_time_ms now)
{
    recorder_clear(&log_);
    CHECK_EQ(feed(&session_, &frame, now, &log_), ACAIA_OK);
}

/** Start sends identify, and nothing else, to a scale that needs no heartbeat. */
static void test_start_sends_identify(void)
{
    start_session(ACAIA_MODEL_ONYX, false);
    CHECK_EQ(log_.count, 1u);
    CHECK(is_send(&log_, 0, ACAIA_COMMAND_IDENTIFY));
    static const uint8_t identify[] = { 0xEF, 0xDD, 0x0B, 0x30, 0x31, 0x32, 0x33, 0x34, 0x35, 0x36,
                                        0x37, 0x38, 0x39, 0x30, 0x31, 0x32, 0x33, 0x34, 0x9A, 0x6D };
    CHECK(test_bytes_equal(log_.effects[0].command.bytes, log_.effects[0].command.length,
                           identify, sizeof(identify)));
}

/** Start sends a heartbeat, then identify, to a scale that needs it. */
static void test_start_sends_heartbeat_then_identify(void)
{
    start_session(ACAIA_MODEL_PEARL_OR_LUNAR, true);
    CHECK_EQ(log_.count, 2u);
    CHECK(is_send(&log_, 0, ACAIA_COMMAND_HEARTBEAT));
    CHECK(is_send(&log_, 1, ACAIA_COMMAND_IDENTIFY));
}

/** The notification request is sent 150 ms after identify. */
static void test_notification_request_after_delay(void)
{
    start_session(ACAIA_MODEL_ONYX, false);
    advance(149u);
    CHECK_EQ(log_.count, 0u);
    advance(150u);
    CHECK_EQ(log_.count, 1u);
    CHECK(is_send(&log_, 0, ACAIA_COMMAND_NOTIFICATION_REQUEST));
    advance(300u);
    CHECK_EQ(log_.count, 0u);
}

/** Identify is repeated every second, each time followed by the notification request. */
static void test_identify_repeated_until_answer(void)
{
    start_session(ACAIA_MODEL_LUNAR, false);
    advance(150u);
    CHECK(is_send(&log_, 0, ACAIA_COMMAND_NOTIFICATION_REQUEST));
    advance(1000u);
    CHECK_EQ(log_.count, 1u);
    CHECK(is_send(&log_, 0, ACAIA_COMMAND_IDENTIFY));
    advance(1150u);
    CHECK(is_send(&log_, 0, ACAIA_COMMAND_NOTIFICATION_REQUEST));
    advance(2000u);
    CHECK(is_send(&log_, 0, ACAIA_COMMAND_IDENTIFY));
    advance(2150u);
    receive(weight_frame(), 2200u);
    CHECK(is_event(&log_, 0, ACAIA_EVENT_READY));
    CHECK(is_event(&log_, 1, ACAIA_EVENT_WEIGHT));
    advance(3000u);
    CHECK_EQ(log_.count, 0u);
}

/** Identify is repeated alongside the heartbeat. */
static void test_identify_repeated_with_heartbeat(void)
{
    start_session(ACAIA_MODEL_PEARL_OR_LUNAR, true);
    advance(150u);
    advance(1000u);
    CHECK_EQ(log_.count, 1u);
    CHECK(is_send(&log_, 0, ACAIA_COMMAND_IDENTIFY));
    advance(1150u);
    advance(2000u);
    CHECK_EQ(log_.count, 2u);
    CHECK(is_send(&log_, 0, ACAIA_COMMAND_IDENTIFY));
    CHECK(is_send(&log_, 1, ACAIA_COMMAND_HEARTBEAT));
}

/** A frame before the notification request counts towards ready; ready follows the request. */
static void test_ready_after_request_and_frame(void)
{
    start_session(ACAIA_MODEL_ONYX, false);
    receive(weight_frame(), 100u);
    CHECK_EQ(count_events(&log_, ACAIA_EVENT_READY), 0u);
    CHECK(!acaia_session_is_ready(&session_));
    advance(150u);
    CHECK_EQ(log_.count, 2u);
    CHECK(is_send(&log_, 0, ACAIA_COMMAND_NOTIFICATION_REQUEST));
    CHECK(is_event(&log_, 1, ACAIA_EVENT_READY));
    CHECK(acaia_session_is_ready(&session_));
    advance(1000u);
    CHECK_EQ(log_.count, 0u); /* The scale answered, so identify is not repeated. */
    receive(weight_frame(), 1100u);
    CHECK_EQ(count_events(&log_, ACAIA_EVENT_READY), 0u); /* Ready is reported once. */
}

/** The heartbeat repeats every 2 seconds, and a late one is not followed by a burst. */
static void test_heartbeat_repeats_without_burst(void)
{
    start_session(ACAIA_MODEL_PEARL_OR_LUNAR, true);
    receive(weight_frame(), 100u);
    advance(1999u);
    CHECK_EQ(count_sends(&log_, ACAIA_COMMAND_HEARTBEAT), 0u);
    advance(2000u);
    CHECK_EQ(count_sends(&log_, ACAIA_COMMAND_HEARTBEAT), 1u);
    receive(weight_frame(), 3000u);
    advance(4500u); /* Late: due at 4000. */
    CHECK_EQ(count_sends(&log_, ACAIA_COMMAND_HEARTBEAT), 1u);
    acaia_time_ms deadline = 0;
    CHECK(acaia_session_next_deadline(&session_, &deadline));
    CHECK_EQ(deadline, 6500u);
    advance(6499u);
    CHECK_EQ(count_sends(&log_, ACAIA_COMMAND_HEARTBEAT), 0u);
}

/** No heartbeat is sent to a scale that needs none. */
static void test_no_heartbeat(void)
{
    start_session(ACAIA_MODEL_PEARL, false);
    size_t heartbeats = 0;
    for (acaia_time_ms now = 100u; now <= 9000u; now += 100u) {
        receive(weight_frame(), now);
        advance(now);
        heartbeats += count_sends(&log_, ACAIA_COMMAND_HEARTBEAT);
    }
    CHECK_EQ(heartbeats, 0u);
}

/** The notification request carries the intervals given to init. */
static void test_intervals_in_sequence(void)
{
    const acaia_intervals intervals = { 500u, 200u, 60000u };
    const acaia_effect_sink sink = recorder_sink(&log_);
    static const uint8_t expected[] = { 0xEF, 0xDD, 0x0C, 0x09, 0x00, 0x05, 0x01, 0x06,
                                        0x02, 0x02, 0x03, 0x04, 0x1A, 0x06 };
    CHECK_EQ(acaia_session_init(&session_, ACAIA_MODEL_ONYX, false, &intervals), ACAIA_OK);
    CHECK_EQ(acaia_session_start(&session_, 0u, &sink), ACAIA_OK);
    advance(150u);
    CHECK(is_send(&log_, 0, ACAIA_COMMAND_NOTIFICATION_REQUEST));
    CHECK(test_bytes_equal(log_.effects[0].command.bytes, log_.effects[0].command.length,
                           expected, sizeof(expected)));
}

/** A frame split over notifications and frames combined in one notification are decoded. */
static void test_frames_in_parts_and_combined(void)
{
    start_session(ACAIA_MODEL_ONYX, false);
    const test_frame frame = weight_frame();
    const acaia_effect_sink sink = recorder_sink(&log_);
    recorder_clear(&log_);
    CHECK_EQ(acaia_session_receive(&session_, frame.bytes, 4u, 10u, &sink), ACAIA_OK);
    CHECK_EQ(log_.count, 0u);
    CHECK_EQ(acaia_session_receive(&session_, &frame.bytes[4], frame.length - 4u, 20u, &sink),
             ACAIA_OK);
    CHECK_EQ(count_events(&log_, ACAIA_EVENT_WEIGHT), 1u);
    uint8_t both[2u * TEST_FRAME_CAPACITY];
    memcpy(both, frame.bytes, frame.length);
    memcpy(&both[frame.length], frame.bytes, frame.length);
    recorder_clear(&log_);
    CHECK_EQ(acaia_session_receive(&session_, both, 2u * frame.length, 30u, &sink), ACAIA_OK);
    CHECK_EQ(count_events(&log_, ACAIA_EVENT_WEIGHT), 2u);
}

/** A rejected frame is reported and does not count as data from the scale. */
static void test_rejected_frame(void)
{
    start_session(ACAIA_MODEL_ONYX, false);
    test_frame frame = weight_frame();
    frame.bytes[frame.length - 1u] ^= 0x01u;
    receive(frame, 100u);
    CHECK_EQ(log_.count, 1u);
    CHECK(is_event(&log_, 0, ACAIA_EVENT_FRAME_REJECTED));
    CHECK_EQ(log_.effects[0].event.frame_error, ACAIA_FRAME_ERROR_CHECKSUM);
    advance(1000u);
    CHECK(is_send(&log_, 0, ACAIA_COMMAND_IDENTIFY)); /* Still waiting for an answer. */
    advance(5000u);
    CHECK(is_event(&log_, 0, ACAIA_EVENT_LOST));
}

/** The session is lost after 5 seconds without a valid frame, and is then over. */
static void test_lost_after_silence(void)
{
    start_session(ACAIA_MODEL_ONYX, false);
    receive(weight_frame(), 1000u);
    advance(5999u);
    CHECK_EQ(count_events(&log_, ACAIA_EVENT_LOST), 0u);
    advance(6000u);
    CHECK_EQ(log_.count, 1u);
    CHECK(is_event(&log_, 0, ACAIA_EVENT_LOST));
    const acaia_effect_sink sink = recorder_sink(&log_);
    acaia_time_ms deadline = 0;
    CHECK(!acaia_session_next_deadline(&session_, &deadline));
    CHECK_EQ(acaia_session_advance(&session_, 7000u, &sink), ACAIA_ERR_INVALID_STATE);
    const test_frame frame = weight_frame();
    CHECK_EQ(feed(&session_, &frame, 7000u, &log_), ACAIA_ERR_INVALID_STATE);
    CHECK_EQ(acaia_session_tare(&session_, 7000u, &sink), ACAIA_ERR_NOT_CONNECTED);
    CHECK(!acaia_session_is_ready(&session_));
}

/** The next deadline is the earliest pending work. */
static void test_next_deadline(void)
{
    acaia_time_ms deadline = 0;
    start_session(ACAIA_MODEL_PEARL_OR_LUNAR, true);
    CHECK(acaia_session_next_deadline(&session_, &deadline));
    CHECK_EQ(deadline, 150u);
    advance(150u);
    CHECK(acaia_session_next_deadline(&session_, &deadline));
    CHECK_EQ(deadline, 1000u);
    receive(weight_frame(), 500u);
    CHECK(acaia_session_next_deadline(&session_, &deadline));
    CHECK_EQ(deadline, 2000u);
    advance(2000u);
    CHECK(acaia_session_next_deadline(&session_, &deadline));
    CHECK_EQ(deadline, 4000u);
    advance(4000u);
    CHECK(acaia_session_next_deadline(&session_, &deadline));
    CHECK_EQ(deadline, 5500u); /* Liveness: the last frame arrived at 500. */
}

/** Times work across the wrap of the 32-bit millisecond counter. */
static void test_time_wraps(void)
{
    const acaia_time_ms start = 0xFFFFFF00u;
    const acaia_effect_sink sink = recorder_sink(&log_);
    acaia_time_ms deadline = 0;
    CHECK_EQ(acaia_session_init(&session_, ACAIA_MODEL_ONYX, false, NULL), ACAIA_OK);
    CHECK_EQ(acaia_session_start(&session_, start, &sink), ACAIA_OK);
    CHECK(acaia_session_next_deadline(&session_, &deadline));
    CHECK_EQ(deadline, (acaia_time_ms)(start + 150u));
    advance(start + 149u);
    CHECK_EQ(log_.count, 0u);
    advance(start + 150u); /* 0x00000096 after the wrap. */
    CHECK(is_send(&log_, 0, ACAIA_COMMAND_NOTIFICATION_REQUEST));
    receive(weight_frame(), start + 200u);
    CHECK(is_event(&log_, 0, ACAIA_EVENT_READY));
    advance(start + 5199u);
    CHECK_EQ(count_events(&log_, ACAIA_EVENT_LOST), 0u);
    advance(start + 5200u);
    CHECK(is_event(&log_, 0, ACAIA_EVENT_LOST));
}

/** A session that is not started, started twice, or closed refuses calls. */
static void test_inactive_session(void)
{
    const acaia_effect_sink sink = recorder_sink(&log_);
    const test_frame frame = weight_frame();
    acaia_time_ms deadline = 0;
    recorder_clear(&log_);
    CHECK_EQ(acaia_session_init(&session_, ACAIA_MODEL_ONYX, false, NULL), ACAIA_OK);
    CHECK(!acaia_session_next_deadline(&session_, &deadline));
    CHECK_EQ(feed(&session_, &frame, 0u, &log_), ACAIA_ERR_INVALID_STATE);
    CHECK_EQ(acaia_session_advance(&session_, 0u, &sink), ACAIA_ERR_INVALID_STATE);
    CHECK_EQ(acaia_session_tare(&session_, 0u, &sink), ACAIA_ERR_NOT_CONNECTED);
    CHECK_EQ(acaia_session_start(&session_, 0u, &sink), ACAIA_OK);
    CHECK_EQ(acaia_session_start(&session_, 0u, &sink), ACAIA_ERR_INVALID_STATE);
    CHECK_EQ(acaia_session_close(&session_), ACAIA_OK);
    recorder_clear(&log_);
    CHECK_EQ(acaia_session_advance(&session_, 200u, &sink), ACAIA_ERR_INVALID_STATE);
    CHECK_EQ(feed(&session_, &frame, 200u, &log_), ACAIA_ERR_INVALID_STATE);
    CHECK_EQ(log_.count, 0u);
    CHECK(!acaia_session_next_deadline(&session_, &deadline));
}

/** NULL pointers and unsupported models are refused. */
static void test_invalid_arguments(void)
{
    const acaia_effect_sink sink = recorder_sink(&log_);
    const acaia_effect_sink empty = { NULL, NULL };
    acaia_time_ms deadline = 0;
    CHECK_EQ(acaia_session_init(NULL, ACAIA_MODEL_ONYX, false, NULL), ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_session_init(&session_, ACAIA_MODEL_NONE, false, NULL),
             ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_session_init(&session_, (acaia_model)99, false, NULL),
             ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_session_init(&session_, ACAIA_MODEL_ONYX, false, NULL), ACAIA_OK);
    CHECK_EQ(acaia_session_start(&session_, 0u, NULL), ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_session_start(&session_, 0u, &empty), ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_session_start(NULL, 0u, &sink), ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_session_receive(&session_, NULL, 3u, 0u, &sink), ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_session_advance(NULL, 0u, &sink), ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_session_set_intervals(&session_, NULL, 0u, &sink), ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_session_timer(&session_, (acaia_timer_action)7, 0u, &sink),
             ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_session_timer_written(NULL, 0u), ACAIA_ERR_INVALID_ARGUMENT);
    CHECK_EQ(acaia_session_close(NULL), ACAIA_ERR_INVALID_ARGUMENT);
    CHECK(!acaia_session_next_deadline(NULL, &deadline));
    CHECK(!acaia_session_next_deadline(&session_, NULL));
    CHECK(!acaia_session_is_ready(NULL));
}

/** Commands are refused before ready, and sent at once after it. */
static void test_commands_after_ready(void)
{
    const acaia_effect_sink sink = recorder_sink(&log_);
    const acaia_intervals intervals = { 200u, 500u, 20000u };
    start_session(ACAIA_MODEL_ONYX, false);
    CHECK_EQ(acaia_session_tare(&session_, 10u, &sink), ACAIA_ERR_NOT_CONNECTED);
    CHECK_EQ(acaia_session_request_status(&session_, 10u, &sink), ACAIA_ERR_NOT_CONNECTED);
    CHECK_EQ(acaia_session_set_intervals(&session_, &intervals, 10u, &sink),
             ACAIA_ERR_NOT_CONNECTED);
    CHECK_EQ(acaia_session_timer(&session_, ACAIA_TIMER_START, 10u, &sink),
             ACAIA_ERR_NOT_CONNECTED);
    CHECK(start_ready(&session_, ACAIA_MODEL_ONYX, &log_));
    CHECK_EQ(acaia_session_tare(&session_, 200u, &sink), ACAIA_OK);
    CHECK_EQ(acaia_session_request_status(&session_, 200u, &sink), ACAIA_OK);
    CHECK_EQ(acaia_session_set_intervals(&session_, &intervals, 200u, &sink), ACAIA_OK);
    CHECK_EQ(log_.count, 3u);
    CHECK(is_send(&log_, 0, ACAIA_COMMAND_TARE));
    CHECK(is_send(&log_, 1, ACAIA_COMMAND_STATUS_REQUEST));
    CHECK(is_send(&log_, 2, ACAIA_COMMAND_NOTIFICATION_REQUEST));
    CHECK_EQ(log_.effects[2].command.bytes[5], 2u);
}

/** A call from inside the effect callback is refused and changes nothing. */
static void test_reentrant_call_is_refused(void)
{
    const acaia_effect_sink sink = recorder_sink(&log_);
    CHECK(start_ready(&session_, ACAIA_MODEL_ONYX, &log_));
    log_.reenter = &session_;
    log_.reenter_result = ACAIA_OK;
    CHECK_EQ(acaia_session_request_status(&session_, 300u, &sink), ACAIA_OK);
    CHECK_EQ(log_.reenter_result, ACAIA_ERR_BUSY);
    CHECK_EQ(log_.count, 1u);
    log_.reenter = NULL;
    CHECK_EQ(acaia_session_tare(&session_, 300u, &sink), ACAIA_OK); /* No longer busy. */
}

const test_case session_tests[] = {
    { "start_sends_identify", test_start_sends_identify },
    { "start_sends_heartbeat_then_identify", test_start_sends_heartbeat_then_identify },
    { "notification_request_after_delay", test_notification_request_after_delay },
    { "identify_repeated_until_answer", test_identify_repeated_until_answer },
    { "identify_repeated_with_heartbeat", test_identify_repeated_with_heartbeat },
    { "ready_after_request_and_frame", test_ready_after_request_and_frame },
    { "heartbeat_repeats_without_burst", test_heartbeat_repeats_without_burst },
    { "no_heartbeat", test_no_heartbeat },
    { "intervals_in_sequence", test_intervals_in_sequence },
    { "frames_in_parts_and_combined", test_frames_in_parts_and_combined },
    { "rejected_frame", test_rejected_frame },
    { "lost_after_silence", test_lost_after_silence },
    { "next_deadline", test_next_deadline },
    { "time_wraps", test_time_wraps },
    { "inactive_session", test_inactive_session },
    { "invalid_arguments", test_invalid_arguments },
    { "commands_after_ready", test_commands_after_ready },
    { "reentrant_call_is_refused", test_reentrant_call_is_refused },
};

const size_t session_test_count = sizeof(session_tests) / sizeof(session_tests[0]);
