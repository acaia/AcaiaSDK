/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file support.c
 * Helpers for the session tests.
 */

#include "support.h"

#include <string.h>

/**
 * Records one effect, and makes the reentrant call when the recorder asks for it.
 *
 * @param context The recorder.
 * @param effect  The effect.
 */
static void record(void *const context, const acaia_effect *const effect)
{
    recorder *const log = (recorder *)context;
    if (log->count < RECORDER_CAPACITY) {
        log->effects[log->count] = *effect;
    }
    log->count++;
    if (log->report_writes != NULL && effect->kind == ACAIA_EFFECT_SEND &&
        effect->command.kind == ACAIA_COMMAND_TIMER) {
        log->written_result = acaia_session_timer_written(log->report_writes, log->written_at);
    }
    if (log->reenter != NULL) {
        const acaia_effect_sink sink = recorder_sink(log);
        log->reenter_result = acaia_session_tare(log->reenter, 0u, &sink);
    }
}

void recorder_clear(recorder *const log)
{
    memset(log, 0, sizeof(*log));
}

acaia_effect_sink recorder_sink(recorder *const log)
{
    const acaia_effect_sink sink = { record, log };
    return sink;
}

test_frame make_frame(const uint8_t type, const uint8_t *const payload, const size_t length)
{
    test_frame frame;
    memset(&frame, 0, sizeof(frame));
    frame.bytes[0] = ACAIA_HEADER_0;
    frame.bytes[1] = ACAIA_HEADER_1;
    frame.bytes[2] = type;
    memcpy(&frame.bytes[3], payload, length);
    if (acaia_checksum(payload, length, &frame.bytes[3u + length]) != ACAIA_OK) {
        return frame; /* An empty frame makes the test fail visibly. */
    }
    frame.length = length + 5u;
    return frame;
}

test_frame weight_frame(void)
{
    static const uint8_t payload[] = { 0x08, 0x05, 0x1A, 0x00, 0x00, 0x00, 0x01, 0x00 };
    return make_frame(0x0C, payload, sizeof(payload));
}

test_frame short_timer_frame(const uint8_t minutes, const uint8_t seconds, const uint8_t tenths)
{
    const uint8_t payload[] = { 0x05, 0x07, minutes, seconds, tenths };
    return make_frame(0x0C, payload, sizeof(payload));
}

test_frame timer_message(const uint8_t action)
{
    const uint8_t payload[] = { 0x09, action };
    return make_frame(0x0D, payload, sizeof(payload));
}

acaia_result feed(acaia_session *const session, const test_frame *const frame,
                  const acaia_time_ms now, recorder *const log)
{
    const acaia_effect_sink sink = recorder_sink(log);
    return acaia_session_receive(session, frame->bytes, frame->length, now, &sink);
}

bool start_ready(acaia_session *const session, const acaia_model model, recorder *const log)
{
    const acaia_effect_sink sink = recorder_sink(log);
    const test_frame frame = weight_frame();
    recorder_clear(log);
    if (acaia_session_init(session, model, false, NULL) != ACAIA_OK ||
        acaia_session_start(session, 0u, &sink) != ACAIA_OK ||
        acaia_session_advance(session, 150u, &sink) != ACAIA_OK ||
        feed(session, &frame, 160u, log) != ACAIA_OK) {
        return false;
    }
    const bool ready = count_events(log, ACAIA_EVENT_READY) == 1u;
    recorder_clear(log);
    return ready && acaia_session_is_ready(session);
}

size_t count_sends(const recorder *const log, const acaia_command_kind kind)
{
    size_t count = 0;
    for (size_t index = 0; index < log->count && index < RECORDER_CAPACITY; index++) {
        count += is_send(log, index, kind) ? 1u : 0u;
    }
    return count;
}

size_t count_events(const recorder *const log, const acaia_event_kind kind)
{
    size_t count = 0;
    for (size_t index = 0; index < log->count && index < RECORDER_CAPACITY; index++) {
        count += is_event(log, index, kind) ? 1u : 0u;
    }
    return count;
}

bool is_send(const recorder *const log, const size_t index, const acaia_command_kind kind)
{
    return index < log->count && index < RECORDER_CAPACITY &&
           log->effects[index].kind == ACAIA_EFFECT_SEND &&
           log->effects[index].command.kind == kind;
}

bool is_event(const recorder *const log, const size_t index, const acaia_event_kind kind)
{
    return index < log->count && index < RECORDER_CAPACITY &&
           log->effects[index].kind == ACAIA_EFFECT_EVENT &&
           log->effects[index].event.kind == kind;
}

bool is_timer(const recorder *const log, const size_t index, const uint8_t minutes,
              const uint8_t seconds, const uint8_t tenths, const bool has_state,
              const acaia_timer_state state)
{
    if (!is_event(log, index, ACAIA_EVENT_TIMER)) {
        return false;
    }
    const acaia_timer *const timer = &log->effects[index].event.timer;
    return timer->minutes == minutes && timer->seconds == seconds && timer->tenths == tenths &&
           timer->has_state == has_state && (!has_state || timer->state == state);
}
