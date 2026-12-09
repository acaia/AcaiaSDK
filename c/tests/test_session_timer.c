/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file test_session_timer.c
 * Tests of the session core for readings that depend on the model and for timer commands:
 * decimal places from the status unit, the unit offset, the Pearl reset residue, Pyxis2 timer
 * messages, the timer command counter, spacing, and queue.
 */

#include <string.h>

#include "support.h"
#include "test.h"

/** The recorder shared by the tests of this file. */
static recorder log_;

/** The session shared by the tests of this file. */
static acaia_session session_;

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

/**
 * Sends a timer command on the shared session after clearing the recorder.
 *
 * @param action The action.
 * @param now    The time.
 * @return The result of `acaia_session_timer`.
 */
static acaia_result timer(const acaia_timer_action action, const acaia_time_ms now)
{
    const acaia_effect_sink sink = recorder_sink(&log_);
    recorder_clear(&log_);
    return acaia_session_timer(&session_, action, now, &sink);
}

/**
 * Sends a timer command and reports its write as finished at the same time.
 *
 * @param action The action.
 * @param now    The time.
 */
static void timer_and_write(const acaia_timer_action action, const acaia_time_ms now)
{
    CHECK_EQ(timer(action, now), ACAIA_OK);
    CHECK(is_send(&log_, 0, ACAIA_COMMAND_TIMER));
    CHECK_EQ(acaia_session_timer_written(&session_, now), ACAIA_OK);
}

/**
 * A status frame with the given payload.
 *
 * @param payload The payload, starting with its length byte.
 * @param length  The number of bytes.
 * @return The frame.
 */
static test_frame status_frame(const uint8_t *const payload, const size_t length)
{
    return make_frame(0x08, payload, length);
}

/** On Cinco and Pyxis the decimal places of the weight follow the unit of the status. */
static void test_decimals_follow_status_unit(void)
{
    static const acaia_model models[] = { ACAIA_MODEL_CINCO, ACAIA_MODEL_PYXIS };
    static const uint8_t ounces[] = { 0x03, 0x5A, 0x05 };
    static const uint8_t grams[] = { 0x03, 0x5A, 0x02 };
    for (size_t index = 0; index < 2u; index++) {
        CHECK(start_ready(&session_, models[index], &log_));
        receive(weight_frame(), 200u);
        CHECK_EQ(log_.effects[0].event.weight.decimal_places, 2u);
        CHECK_EQ(log_.effects[0].event.weight.unit, ACAIA_UNIT_GRAMS);
        receive(status_frame(ounces, sizeof(ounces)), 300u);
        receive(weight_frame(), 400u);
        CHECK_EQ(log_.effects[0].event.weight.decimal_places, 4u);
        CHECK_EQ(log_.effects[0].event.weight.unit, ACAIA_UNIT_OUNCES);
        CHECK_EQ(log_.effects[0].event.weight.raw, 26u);
        receive(status_frame(grams, sizeof(grams)), 500u);
        receive(weight_frame(), 600u);
        CHECK_EQ(log_.effects[0].event.weight.decimal_places, 2u);
    }
}

/** Other models keep the decimal places of the weight item. */
static void test_other_models_keep_decimals(void)
{
    static const acaia_model models[] = { ACAIA_MODEL_PEARL_S, ACAIA_MODEL_UMBRA, ACAIA_MODEL_ONYX };
    static const uint8_t ounces[] = { 0x05, 0x5A, 0x05, 0x00, 0x05 };
    for (size_t index = 0; index < 3u; index++) {
        CHECK(start_ready(&session_, models[index], &log_));
        receive(status_frame(ounces, sizeof(ounces)), 300u);
        receive(weight_frame(), 400u);
        CHECK_EQ(log_.effects[0].event.weight.decimal_places, 1u);
        CHECK_EQ(log_.effects[0].event.weight.unit, ACAIA_UNIT_GRAMS);
    }
}

/** A status message reports the battery level, then the status. Onyx reports no unit. */
static void test_status_reports_battery_then_status(void)
{
    static const uint8_t payload[] = { 0x03, 0xDA, 0x05 };
    CHECK(start_ready(&session_, ACAIA_MODEL_ONYX, &log_));
    receive(status_frame(payload, sizeof(payload)), 300u);
    CHECK_EQ(log_.count, 2u);
    CHECK(is_event(&log_, 0, ACAIA_EVENT_BATTERY));
    CHECK_EQ(log_.effects[0].event.battery_percent, 90u);
    CHECK(is_event(&log_, 1, ACAIA_EVENT_STATUS));
    CHECK_EQ(log_.effects[1].event.status.battery_percent, 90u);
    CHECK(!log_.effects[1].event.status.has_unit);
    static const uint8_t too_short[] = { 0x01 };
    receive(status_frame(too_short, sizeof(too_short)), 400u);
    CHECK_EQ(log_.count, 0u);
}

/** Cosmo, Pyxis2, Umbra, and the unnamed family read the unit at byte 4; Pearl at byte 2. */
static void test_status_unit_offset(void)
{
    static const acaia_model models[] = { ACAIA_MODEL_COSMO, ACAIA_MODEL_PYXIS_2,
                                          ACAIA_MODEL_UMBRA, ACAIA_MODEL_OTHER };
    static const uint8_t payload[] = { 0x05, 0x5A, 0x00, 0x00, 0x05 };
    for (size_t index = 0; index < 4u; index++) {
        CHECK(start_ready(&session_, models[index], &log_));
        receive(status_frame(payload, sizeof(payload)), 300u);
        CHECK(log_.effects[1].event.status.has_unit);
        CHECK_EQ(log_.effects[1].event.status.unit, ACAIA_UNIT_OUNCES);
    }
    CHECK(start_ready(&session_, ACAIA_MODEL_PEARL, &log_));
    receive(status_frame(payload, sizeof(payload)), 300u);
    CHECK_EQ(log_.effects[1].event.status.unit, ACAIA_UNIT_GRAMS);
}

/** Seen on a Pearl: after a reset the scale sends `00 00 02`, which reads as zero. */
static void test_pearl_reset_residue(void)
{
    CHECK(start_ready(&session_, ACAIA_MODEL_PEARL, &log_));
    receive(short_timer_frame(0, 9, 2), 200u);
    CHECK(is_timer(&log_, 0, 0, 9, 2, false, ACAIA_TIMER_STATE_READY));
    timer_and_write(ACAIA_TIMER_RESET, 210u);
    receive(short_timer_frame(0, 9, 2), 300u); /* The scale has not acted on it yet. */
    CHECK(is_timer(&log_, 0, 0, 9, 2, false, ACAIA_TIMER_STATE_READY));
    receive(short_timer_frame(0, 0, 2), 400u);
    CHECK(is_timer(&log_, 0, 0, 0, 0, false, ACAIA_TIMER_STATE_READY));
    receive(short_timer_frame(0, 0, 2), 500u);
    CHECK(is_timer(&log_, 0, 0, 0, 0, false, ACAIA_TIMER_STATE_READY));
    timer_and_write(ACAIA_TIMER_START, 600u);
    receive(short_timer_frame(0, 0, 2), 700u);
    CHECK(is_timer(&log_, 0, 0, 0, 0, false, ACAIA_TIMER_STATE_READY));
    receive(short_timer_frame(0, 0, 4), 800u);
    CHECK(is_timer(&log_, 0, 0, 0, 4, false, ACAIA_TIMER_STATE_READY));
    receive(short_timer_frame(0, 0, 2), 900u);
    CHECK(is_timer(&log_, 0, 0, 0, 2, false, ACAIA_TIMER_STATE_READY));
}

/** Without a reset command, a timer in its first second is reported as it is. */
static void test_first_second_without_reset(void)
{
    CHECK(start_ready(&session_, ACAIA_MODEL_PEARL, &log_));
    timer_and_write(ACAIA_TIMER_START, 200u);
    receive(short_timer_frame(0, 0, 2), 300u);
    CHECK(is_timer(&log_, 0, 0, 0, 2, false, ACAIA_TIMER_STATE_READY));
    receive(short_timer_frame(0, 0, 2), 400u);
    CHECK(is_timer(&log_, 0, 0, 0, 2, false, ACAIA_TIMER_STATE_READY));
}

/** On Pyxis2 the timer message gives the state, which the timer items then carry. */
static void test_pyxis2_timer_message_sets_state(void)
{
    CHECK(start_ready(&session_, ACAIA_MODEL_PYXIS_2, &log_));
    receive(short_timer_frame(0, 8, 5), 200u);
    CHECK(is_timer(&log_, 0, 0, 8, 5, false, ACAIA_TIMER_STATE_READY));
    receive(timer_message(0x00), 210u);
    CHECK_EQ(log_.count, 1u);
    CHECK(is_timer(&log_, 0, 0, 8, 5, true, ACAIA_TIMER_STATE_RUNNING));
    receive(short_timer_frame(0, 8, 5), 220u);
    CHECK(is_timer(&log_, 0, 0, 8, 5, true, ACAIA_TIMER_STATE_RUNNING));
    receive(timer_message(0x02), 230u);
    CHECK(is_timer(&log_, 0, 0, 8, 5, true, ACAIA_TIMER_STATE_STOPPED));
    receive(short_timer_frame(0, 8, 5), 240u);
    CHECK(is_timer(&log_, 0, 0, 8, 5, true, ACAIA_TIMER_STATE_STOPPED));
    receive(timer_message(0x01), 250u);
    CHECK(is_timer(&log_, 0, 0, 0, 0, true, ACAIA_TIMER_STATE_READY));
}

/** Before any timer item, a timer message has no value to report; the next item has the state. */
static void test_pyxis2_message_before_timer_item(void)
{
    CHECK(start_ready(&session_, ACAIA_MODEL_PYXIS_2, &log_));
    receive(timer_message(0x00), 200u);
    CHECK_EQ(log_.count, 0u);
    receive(short_timer_frame(0, 8, 5), 210u);
    CHECK(is_timer(&log_, 0, 0, 8, 5, true, ACAIA_TIMER_STATE_RUNNING));
}

/** A timer command from the application makes the Pyxis2 timer state unknown. */
static void test_pyxis2_command_clears_state(void)
{
    CHECK(start_ready(&session_, ACAIA_MODEL_PYXIS_2, &log_));
    receive(timer_message(0x00), 200u);
    timer_and_write(ACAIA_TIMER_STOP, 205u);
    receive(short_timer_frame(0, 8, 5), 210u);
    CHECK(is_timer(&log_, 0, 0, 8, 5, false, ACAIA_TIMER_STATE_READY));
    receive(timer_message(0x02), 220u);
    CHECK(is_timer(&log_, 0, 0, 8, 5, true, ACAIA_TIMER_STATE_STOPPED));
}

/** A timer message with an unknown action changes nothing. */
static void test_pyxis2_unknown_action(void)
{
    CHECK(start_ready(&session_, ACAIA_MODEL_PYXIS_2, &log_));
    receive(timer_message(0x00), 200u);
    receive(timer_message(0x7F), 210u);
    CHECK_EQ(log_.count, 0u);
    receive(short_timer_frame(0, 8, 5), 220u);
    CHECK(is_timer(&log_, 0, 0, 8, 5, true, ACAIA_TIMER_STATE_RUNNING));
}

/** Other models ignore the timer message, which still counts as a frame from the scale. */
static void test_timer_message_on_other_models(void)
{
    static const acaia_model models[] = { ACAIA_MODEL_PEARL, ACAIA_MODEL_LUNAR, ACAIA_MODEL_ONYX,
                                          ACAIA_MODEL_UMBRA };
    for (size_t index = 0; index < 4u; index++) {
        const acaia_effect_sink sink = recorder_sink(&log_);
        CHECK_EQ(acaia_session_init(&session_, models[index], false, NULL), ACAIA_OK);
        CHECK_EQ(acaia_session_start(&session_, 0u, &sink), ACAIA_OK);
        receive(timer_message(0x00), 100u);
        CHECK_EQ(log_.count, 0u);
        recorder_clear(&log_);
        CHECK_EQ(acaia_session_advance(&session_, 150u, &sink), ACAIA_OK);
        CHECK(is_event(&log_, 1, ACAIA_EVENT_READY));
    }
}

/** The counter goes up by one with each timer command and wraps from 255 to 0. */
static void test_timer_counter_wraps(void)
{
    CHECK(start_ready(&session_, ACAIA_MODEL_ONYX, &log_));
    acaia_time_ms now = 200u;
    for (unsigned count = 0; count < 258u; count++) {
        const acaia_timer_action action = (acaia_timer_action)(count % 3u);
        timer_and_write(action, now);
        CHECK_EQ(log_.effects[0].command.bytes[3], (uint8_t)count);
        CHECK_EQ(log_.effects[0].command.bytes[4], (uint8_t)action);
        now += ACAIA_TIMER_COMMAND_SPACING_MS + 1u;
        receive(weight_frame(), now); /* Keeps the session alive. */
    }
}

/**
 * A second timer command waits from the end of the previous write until the clock shows more than
 * 250 ms: two times that a millisecond clock gives 250 ms apart can be almost 1 ms closer.
 */
static void test_timer_spacing_from_write_end(void)
{
    const acaia_effect_sink sink = recorder_sink(&log_);
    acaia_time_ms deadline = 0;
    CHECK(start_ready(&session_, ACAIA_MODEL_ONYX, &log_));
    CHECK_EQ(timer(ACAIA_TIMER_RESET, 1000u), ACAIA_OK);
    CHECK(is_send(&log_, 0, ACAIA_COMMAND_TIMER));
    CHECK_EQ(timer(ACAIA_TIMER_START, 1010u), ACAIA_OK);
    CHECK_EQ(log_.count, 0u); /* Queued: the first write has not finished. */
    recorder_clear(&log_);
    CHECK_EQ(acaia_session_advance(&session_, 1090u, &sink), ACAIA_OK);
    CHECK_EQ(count_sends(&log_, ACAIA_COMMAND_TIMER), 0u);
    CHECK_EQ(acaia_session_timer_written(&session_, 1100u), ACAIA_OK);
    CHECK(acaia_session_next_deadline(&session_, &deadline));
    CHECK_EQ(deadline, 1351u);
    recorder_clear(&log_);
    CHECK_EQ(acaia_session_advance(&session_, 1350u, &sink), ACAIA_OK);
    CHECK_EQ(count_sends(&log_, ACAIA_COMMAND_TIMER), 0u);
    CHECK_EQ(acaia_session_tare(&session_, 1350u, &sink), ACAIA_OK); /* Other commands go now. */
    CHECK(is_send(&log_, 0, ACAIA_COMMAND_TARE));
    recorder_clear(&log_);
    CHECK_EQ(acaia_session_advance(&session_, 1351u, &sink), ACAIA_OK);
    CHECK_EQ(log_.count, 1u);
    CHECK(is_send(&log_, 0, ACAIA_COMMAND_TIMER));
    CHECK_EQ(log_.effects[0].command.bytes[3], 1u);
    CHECK_EQ(log_.effects[0].command.bytes[4], (uint8_t)ACAIA_TIMER_START);
    CHECK_EQ(acaia_session_timer_written(&session_, 1360u), ACAIA_OK);
    CHECK_EQ(timer(ACAIA_TIMER_STOP, 1610u), ACAIA_OK);
    CHECK_EQ(log_.count, 0u);
    CHECK_EQ(timer(ACAIA_TIMER_STOP, 1611u), ACAIA_OK); /* Sends the first queued one. */
    CHECK_EQ(log_.count, 1u);
}

/** The queue holds ACAIA_TIMER_QUEUE_CAPACITY commands; closing the session drops them. */
static void test_timer_queue_full_and_close(void)
{
    const acaia_effect_sink sink = recorder_sink(&log_);
    CHECK(start_ready(&session_, ACAIA_MODEL_ONYX, &log_));
    CHECK_EQ(timer(ACAIA_TIMER_START, 200u), ACAIA_OK);
    for (unsigned index = 0; index < ACAIA_TIMER_QUEUE_CAPACITY; index++) {
        CHECK_EQ(timer(ACAIA_TIMER_STOP, 200u), ACAIA_OK);
    }
    CHECK_EQ(timer(ACAIA_TIMER_STOP, 200u), ACAIA_ERR_QUEUE_FULL);
    CHECK_EQ(acaia_session_timer_written(&session_, 200u), ACAIA_OK);
    CHECK_EQ(acaia_session_timer_written(&session_, 200u), ACAIA_ERR_INVALID_STATE);
    CHECK_EQ(acaia_session_close(&session_), ACAIA_OK);
    recorder_clear(&log_);
    CHECK_EQ(acaia_session_advance(&session_, 1000u, &sink), ACAIA_ERR_INVALID_STATE);
    CHECK_EQ(log_.count, 0u);
    CHECK_EQ(timer(ACAIA_TIMER_START, 1000u), ACAIA_ERR_NOT_CONNECTED);
}

/** Umbra has no timer: timer commands are refused and use up no counter value. */
static void test_no_timer_on_umbra(void)
{
    CHECK(start_ready(&session_, ACAIA_MODEL_UMBRA, &log_));
    CHECK_EQ(timer(ACAIA_TIMER_START, 200u), ACAIA_ERR_NO_TIMER);
    CHECK_EQ(log_.count, 0u);
    CHECK_EQ(acaia_session_timer_written(&session_, 200u), ACAIA_ERR_INVALID_STATE);
    CHECK(start_ready(&session_, ACAIA_MODEL_PYXIS, &log_));
    timer_and_write(ACAIA_TIMER_START, 200u);
    CHECK_EQ(log_.effects[0].command.bytes[3], 0u);
}

/** A transport can report a timer write from inside the effect callback. */
static void test_timer_written_from_callback(void)
{
    const acaia_effect_sink sink = recorder_sink(&log_);
    CHECK(start_ready(&session_, ACAIA_MODEL_LUNAR, &log_));
    log_.report_writes = &session_;
    log_.written_at = 500u;
    log_.written_result = ACAIA_ERR_BUSY;
    CHECK_EQ(acaia_session_timer(&session_, ACAIA_TIMER_RESET, 490u, &sink), ACAIA_OK);
    CHECK_EQ(log_.written_result, ACAIA_OK);
    CHECK_EQ(acaia_session_timer(&session_, ACAIA_TIMER_START, 500u, &sink), ACAIA_OK);
    CHECK_EQ(count_sends(&log_, ACAIA_COMMAND_TIMER), 1u);
    log_.written_at = 751u;
    CHECK_EQ(acaia_session_advance(&session_, 750u, &sink), ACAIA_OK);
    CHECK_EQ(count_sends(&log_, ACAIA_COMMAND_TIMER), 1u);
    CHECK_EQ(acaia_session_advance(&session_, 751u, &sink), ACAIA_OK);
    CHECK_EQ(count_sends(&log_, ACAIA_COMMAND_TIMER), 2u);
    CHECK_EQ(log_.written_result, ACAIA_OK);
    log_.report_writes = NULL;
}

const test_case session_timer_tests[] = {
    { "decimals_follow_status_unit", test_decimals_follow_status_unit },
    { "other_models_keep_decimals", test_other_models_keep_decimals },
    { "status_reports_battery_then_status", test_status_reports_battery_then_status },
    { "status_unit_offset", test_status_unit_offset },
    { "pearl_reset_residue", test_pearl_reset_residue },
    { "first_second_without_reset", test_first_second_without_reset },
    { "pyxis2_timer_message_sets_state", test_pyxis2_timer_message_sets_state },
    { "pyxis2_message_before_timer_item", test_pyxis2_message_before_timer_item },
    { "pyxis2_command_clears_state", test_pyxis2_command_clears_state },
    { "pyxis2_unknown_action", test_pyxis2_unknown_action },
    { "timer_message_on_other_models", test_timer_message_on_other_models },
    { "timer_counter_wraps", test_timer_counter_wraps },
    { "timer_spacing_from_write_end", test_timer_spacing_from_write_end },
    { "timer_queue_full_and_close", test_timer_queue_full_and_close },
    { "no_timer_on_umbra", test_no_timer_on_umbra },
    { "timer_written_from_callback", test_timer_written_from_callback },
};

const size_t session_timer_test_count = sizeof(session_timer_tests) / sizeof(session_timer_tests[0]);
