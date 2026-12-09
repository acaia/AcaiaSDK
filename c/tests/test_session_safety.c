/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file test_session_safety.c
 * Tests of calls made from inside callbacks, of long gaps between calls, and of the timeout for
 * timer command writes that are never reported. Run them with AddressSanitizer: the reentrancy
 * tests guard against memory corruption.
 */

#include <string.h>

#include "support.h"
#include "test.h"

/** 2^31 ms: about 24.9 days, half the range of the time counter. */
#define HALF_RANGE_MS 0x80000000u

/** The recorder shared by the tests of this file. */
static recorder log_;

/** The session shared by the tests of this file. */
static acaia_session session_;

/** What the reentrant effect callback does on the first weight event. */
typedef enum reentry {
    /** Calls `acaia_session_init`. */
    REENTRY_INIT,

    /** Calls `acaia_session_close`. */
    REENTRY_CLOSE
} reentry;

/** The state of the reentrant effect callback. */
typedef struct reentrant {
    /** What to call. */
    reentry call;

    /** Whether the call has been made. */
    bool done;

    /** Its result. */
    acaia_result result;

    /** The number of weight events seen. */
    size_t weights;
} reentrant;

/**
 * An effect callback that calls into the session on the first weight event.
 *
 * @param context The `reentrant` state.
 * @param effect  The effect.
 */
static void reenter_on_weight(void *const context, const acaia_effect *const effect)
{
    reentrant *const state = (reentrant *)context;
    if (effect->kind != ACAIA_EFFECT_EVENT || effect->event.kind != ACAIA_EVENT_WEIGHT) {
        return;
    }
    state->weights++;
    if (state->done) {
        return;
    }
    state->done = true;
    state->result = state->call == REENTRY_INIT
                        ? acaia_session_init(&session_, ACAIA_MODEL_LUNAR, false, NULL)
                        : acaia_session_close(&session_);
}

/**
 * Two weight frames, and the start of a third, in one notification.
 *
 * @param bytes Receives the bytes.
 * @return The number of bytes.
 */
static size_t two_weights_and_a_part(uint8_t *const bytes)
{
    const test_frame frame = weight_frame();
    memcpy(bytes, frame.bytes, frame.length);
    memcpy(&bytes[frame.length], frame.bytes, frame.length);
    memcpy(&bytes[2u * frame.length], frame.bytes, 6u);
    return 2u * frame.length + 6u;
}

/**
 * Runs a reentrant call from the callback of a receive call with several frames.
 *
 * @param call What the callback calls.
 */
static void check_refused_from_callback(const reentry call)
{
    uint8_t bytes[3u * TEST_FRAME_CAPACITY];
    reentrant state;
    memset(&state, 0, sizeof(state));
    state.call = call;
    const acaia_effect_sink sink = { reenter_on_weight, &state };
    CHECK(start_ready(&session_, ACAIA_MODEL_LUNAR, &log_));
    const size_t length = two_weights_and_a_part(bytes);
    CHECK_EQ(acaia_session_receive(&session_, bytes, length, 200u, &sink), ACAIA_OK);
    CHECK(state.done);
    CHECK_EQ(state.result, ACAIA_ERR_BUSY);
    CHECK_EQ(state.weights, 2u);
    CHECK(acaia_session_is_ready(&session_));
    /* The session kept the partial frame: the rest completes it. */
    const test_frame frame = weight_frame();
    CHECK_EQ(acaia_session_receive(&session_, &frame.bytes[6], frame.length - 6u, 210u, &sink),
             ACAIA_OK);
    CHECK_EQ(state.weights, 3u);
}

/** `acaia_session_init` from inside the effect callback is refused and changes nothing. */
static void test_init_from_callback_is_refused(void)
{
    check_refused_from_callback(REENTRY_INIT);
}

/** `acaia_session_close` from inside the effect callback is refused and changes nothing. */
static void test_close_from_callback_is_refused(void)
{
    check_refused_from_callback(REENTRY_CLOSE);
}

/** What the assembler callback does on the first frame, and what it saw. */
typedef struct assembler_probe {
    /** The assembler. */
    acaia_assembler *assembler;

    /** Whether to empty the assembler on the first frame; otherwise feed it `extra`. */
    bool reset;

    /** The bytes to feed from the callback. */
    test_frame extra;

    /** The result of the nested call. */
    acaia_result result;

    /** The first payload byte of each frame reported, in order. */
    uint8_t firsts[8];

    /** The number of frames reported. */
    size_t count;
} assembler_probe;

/**
 * Records a frame, and calls into the assembler on the first one.
 *
 * @param context The probe.
 * @param frame   The frame.
 */
static void on_probe_frame(void *const context, const acaia_frame *const frame)
{
    assembler_probe *const probe = (assembler_probe *)context;
    if (probe->count < sizeof(probe->firsts)) {
        probe->firsts[probe->count] = frame->valid ? frame->payload[0] : 0u;
    }
    probe->count++;
    if (probe->count != 1u) {
        return;
    }
    probe->result = probe->reset
                        ? acaia_assembler_init(probe->assembler)
                        : acaia_assembler_feed(probe->assembler, probe->extra.bytes,
                                               probe->extra.length, on_probe_frame, probe);
}

/**
 * Three event frames that differ in their first payload byte (the length byte), in one buffer,
 * optionally followed by the first five bytes of a fourth.
 *
 * @param bytes    Receives the bytes.
 * @param with_part Whether to add the partial frame.
 * @return The number of bytes.
 */
static size_t three_frames(uint8_t *const bytes, const bool with_part)
{
    static const uint8_t battery[] = { 0x03, 0x06, 0x50 };
    static const uint8_t timer[] = { 0x05, 0x07, 0x00, 0x01, 0x02 };
    const test_frame frames[] = { weight_frame(), make_frame(0x0C, battery, sizeof(battery)),
                                  make_frame(0x0C, timer, sizeof(timer)) };
    size_t length = 0;
    for (size_t index = 0; index < 3u; index++) {
        memcpy(&bytes[length], frames[index].bytes, frames[index].length);
        length += frames[index].length;
    }
    if (!with_part) {
        return length;
    }
    memcpy(&bytes[length], frames[0].bytes, 5u);
    return length + 5u;
}

/** `acaia_assembler_init` from inside the callback empties the assembler and stops the feed. */
static void test_assembler_init_from_callback(void)
{
    acaia_assembler assembler;
    uint8_t bytes[4u * TEST_FRAME_CAPACITY];
    assembler_probe probe;
    memset(&probe, 0, sizeof(probe));
    probe.assembler = &assembler;
    probe.reset = true;
    CHECK_EQ(acaia_assembler_init(&assembler), ACAIA_OK);
    const size_t length = three_frames(bytes, true);
    CHECK_EQ(acaia_assembler_feed(&assembler, bytes, length, on_probe_frame, &probe), ACAIA_OK);
    CHECK_EQ(probe.result, ACAIA_OK);
    CHECK_EQ(probe.count, 1u);
    CHECK_EQ(probe.firsts[0], 0x08u);
    CHECK_EQ(assembler.count, 0u);
    const test_frame frame = weight_frame();
    CHECK_EQ(acaia_assembler_feed(&assembler, frame.bytes, frame.length, on_probe_frame, &probe),
             ACAIA_OK);
    CHECK_EQ(probe.count, 2u);
}

/** `acaia_assembler_feed` from inside the callback reports every frame, in order. */
static void test_assembler_feed_from_callback(void)
{
    static const uint8_t status[] = { 0x02, 0x40 };
    acaia_assembler assembler;
    uint8_t bytes[4u * TEST_FRAME_CAPACITY];
    assembler_probe probe;
    memset(&probe, 0, sizeof(probe));
    probe.assembler = &assembler;
    probe.extra = make_frame(0x08, status, sizeof(status));
    CHECK_EQ(acaia_assembler_init(&assembler), ACAIA_OK);
    const size_t length = three_frames(bytes, false);
    CHECK_EQ(acaia_assembler_feed(&assembler, bytes, length, on_probe_frame, &probe), ACAIA_OK);
    CHECK_EQ(probe.result, ACAIA_OK);
    CHECK_EQ(probe.count, 4u);
    CHECK_EQ(probe.firsts[0], 0x08u);
    CHECK_EQ(probe.firsts[1], 0x03u);
    CHECK_EQ(probe.firsts[2], 0x05u);
    CHECK_EQ(probe.firsts[3], 0x02u);
    CHECK_EQ(assembler.count, 0u);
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

/** A timer command is sent at once more than 2^31 ms after the previous timer write. */
static void test_timer_after_long_gap(void)
{
    CHECK(start_ready(&session_, ACAIA_MODEL_LUNAR, &log_));
    CHECK_EQ(timer(ACAIA_TIMER_START, 200u), ACAIA_OK);
    CHECK_EQ(acaia_session_timer_written(&session_, 200u), ACAIA_OK);
    const acaia_time_ms later = 200u + HALF_RANGE_MS + 1000u;
    const test_frame frame = weight_frame();
    CHECK_EQ(feed(&session_, &frame, later, &log_), ACAIA_OK);
    CHECK_EQ(timer(ACAIA_TIMER_STOP, later), ACAIA_OK);
    CHECK_EQ(count_sends(&log_, ACAIA_COMMAND_TIMER), 1u);
    acaia_time_ms deadline = 0;
    CHECK(acaia_session_next_deadline(&session_, &deadline));
    CHECK_EQ(deadline, later + ACAIA_TIMER_WRITE_TIMEOUT_MS);
}

/** The liveness check and the heartbeat work after a gap of more than 2^31 ms between calls. */
static void test_long_gap_between_calls(void)
{
    const acaia_effect_sink sink = recorder_sink(&log_);
    const acaia_time_ms later = 160u + HALF_RANGE_MS + 1000u;
    CHECK(start_ready(&session_, ACAIA_MODEL_LUNAR, &log_));
    CHECK_EQ(acaia_session_advance(&session_, later, &sink), ACAIA_OK);
    CHECK(is_event(&log_, 0, ACAIA_EVENT_LOST));

    CHECK_EQ(acaia_session_init(&session_, ACAIA_MODEL_LUNAR, true, NULL), ACAIA_OK);
    CHECK_EQ(acaia_session_start(&session_, 0u, &sink), ACAIA_OK);
    const test_frame frame = weight_frame();
    CHECK_EQ(feed(&session_, &frame, later, &log_), ACAIA_OK);
    recorder_clear(&log_);
    CHECK_EQ(acaia_session_advance(&session_, later, &sink), ACAIA_OK);
    CHECK_EQ(count_sends(&log_, ACAIA_COMMAND_HEARTBEAT), 1u);
    CHECK_EQ(count_sends(&log_, ACAIA_COMMAND_NOTIFICATION_REQUEST), 1u);
    acaia_time_ms deadline = 0;
    CHECK(acaia_session_next_deadline(&session_, &deadline));
    CHECK_EQ(deadline, later + ACAIA_HEARTBEAT_INTERVAL_MS);
}

/** A timer write that is never reported counts as finished after the timeout. */
static void test_unreported_timer_write_times_out(void)
{
    const acaia_effect_sink sink = recorder_sink(&log_);
    acaia_time_ms deadline = 0;
    CHECK(start_ready(&session_, ACAIA_MODEL_LUNAR, &log_));
    CHECK_EQ(timer(ACAIA_TIMER_START, 200u), ACAIA_OK);
    CHECK_EQ(count_sends(&log_, ACAIA_COMMAND_TIMER), 1u);
    CHECK_EQ(timer(ACAIA_TIMER_STOP, 300u), ACAIA_OK);
    CHECK_EQ(log_.count, 0u);
    CHECK(acaia_session_next_deadline(&session_, &deadline));
    CHECK_EQ(deadline, 200u + ACAIA_TIMER_WRITE_TIMEOUT_MS);
    const test_frame frame = weight_frame();
    CHECK_EQ(feed(&session_, &frame, 1100u, &log_), ACAIA_OK); /* Keeps the session alive. */
    recorder_clear(&log_);
    CHECK_EQ(acaia_session_advance(&session_, 1199u, &sink), ACAIA_OK);
    CHECK_EQ(log_.count, 0u);
    CHECK_EQ(acaia_session_advance(&session_, 1200u, &sink), ACAIA_OK);
    CHECK_EQ(log_.count, 0u); /* The write counts as finished at 1200: the spacing follows. */
    CHECK_EQ(acaia_session_timer_written(&session_, 1210u), ACAIA_ERR_INVALID_STATE);
    CHECK(acaia_session_next_deadline(&session_, &deadline));
    CHECK_EQ(deadline, 1200u + ACAIA_TIMER_COMMAND_SPACING_MS + 1u);
    CHECK_EQ(acaia_session_advance(&session_, 1450u, &sink), ACAIA_OK);
    CHECK_EQ(count_sends(&log_, ACAIA_COMMAND_TIMER), 0u);
    CHECK_EQ(acaia_session_advance(&session_, 1451u, &sink), ACAIA_OK);
    CHECK_EQ(count_sends(&log_, ACAIA_COMMAND_TIMER), 1u);
    CHECK_EQ(log_.effects[0].command.bytes[4], (uint8_t)ACAIA_TIMER_STOP);
}

const test_case session_safety_tests[] = {
    { "init_from_callback_is_refused", test_init_from_callback_is_refused },
    { "close_from_callback_is_refused", test_close_from_callback_is_refused },
    { "assembler_init_from_callback", test_assembler_init_from_callback },
    { "assembler_feed_from_callback", test_assembler_feed_from_callback },
    { "timer_after_long_gap", test_timer_after_long_gap },
    { "long_gap_between_calls", test_long_gap_between_calls },
    { "unreported_timer_write_times_out", test_unreported_timer_write_times_out },
};

const size_t session_safety_test_count = sizeof(session_safety_tests) / sizeof(session_safety_tests[0]);
