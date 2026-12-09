/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file support.h
 * Helpers for the session tests: an effect recorder and frame builders.
 */

#ifndef ACAIA_TEST_SUPPORT_H
#define ACAIA_TEST_SUPPORT_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "acaia/acaia.h"

/** The number of effects a recorder keeps. */
#define RECORDER_CAPACITY 64

/** The longest frame the tests build. */
#define TEST_FRAME_CAPACITY 64

/** Collects the effects of session calls. */
typedef struct recorder {
    /** The effects, in order. */
    acaia_effect effects[RECORDER_CAPACITY];

    /** The number of effects, which can exceed the capacity if too many arrive. */
    size_t count;

    /** When set, the callback calls `acaia_session_tare` on this session (reentrancy test). */
    acaia_session *reenter;

    /** The result of the reentrant call. */
    acaia_result reenter_result;

    /** When set, the callback reports each timer write to this session at `written_at`. */
    acaia_session *report_writes;

    /** The time passed to `acaia_session_timer_written` from the callback. */
    acaia_time_ms written_at;

    /** The result of the last `acaia_session_timer_written` from the callback. */
    acaia_result written_result;
} recorder;

/** A frame built by a test. */
typedef struct test_frame {
    /** The bytes. */
    uint8_t bytes[TEST_FRAME_CAPACITY];

    /** The number of bytes. */
    size_t length;
} test_frame;

/**
 * Empties a recorder.
 *
 * @param log The recorder.
 */
void recorder_clear(recorder *log);

/**
 * A sink that records into `log`.
 *
 * @param log The recorder.
 * @return The sink.
 */
acaia_effect_sink recorder_sink(recorder *log);

/**
 * Builds a frame with a valid checksum.
 *
 * @param type    The message type.
 * @param payload The payload.
 * @param length  The number of payload bytes, at most TEST_FRAME_CAPACITY - 5.
 * @return The frame.
 */
test_frame make_frame(uint8_t type, const uint8_t *payload, size_t length);

/**
 * An event message with one weight item of 2.6 g, decimal places 1.
 *
 * @return The frame.
 */
test_frame weight_frame(void);

/**
 * An event message with one 3-byte timer item.
 *
 * @param minutes Minutes.
 * @param seconds Seconds.
 * @param tenths  Tenths.
 * @return The frame.
 */
test_frame short_timer_frame(uint8_t minutes, uint8_t seconds, uint8_t tenths);

/**
 * A timer message (type `0D`) with an action byte.
 *
 * @param action The second payload byte.
 * @return The frame.
 */
test_frame timer_message(uint8_t action);

/**
 * Feeds a frame to a session.
 *
 * @param session The session.
 * @param frame   The frame.
 * @param now     The time.
 * @param log     Receives the effects.
 * @return The result of `acaia_session_receive`.
 */
acaia_result feed(acaia_session *session, const test_frame *frame, acaia_time_ms now,
                  recorder *log);

/**
 * Initialises and starts a session at time 0, sends the notification request at 150 ms, and
 * delivers a weight frame at 160 ms, so that the session is ready. Then clears the recorder.
 *
 * @param session The session.
 * @param model   The model.
 * @param log     The recorder.
 * @return true when the session reported ready.
 */
bool start_ready(acaia_session *session, acaia_model model, recorder *log);

/**
 * The number of send effects of a kind.
 *
 * @param log  The recorder.
 * @param kind The command kind.
 * @return The count.
 */
size_t count_sends(const recorder *log, acaia_command_kind kind);

/**
 * The number of event effects of a kind.
 *
 * @param log  The recorder.
 * @param kind The event kind.
 * @return The count.
 */
size_t count_events(const recorder *log, acaia_event_kind kind);

/**
 * Whether effect `index` sends a command of `kind`.
 *
 * @param log   The recorder.
 * @param index The effect index.
 * @param kind  The command kind.
 * @return true when it does.
 */
bool is_send(const recorder *log, size_t index, acaia_command_kind kind);

/**
 * Whether effect `index` reports an event of `kind`.
 *
 * @param log   The recorder.
 * @param index The effect index.
 * @param kind  The event kind.
 * @return true when it does.
 */
bool is_event(const recorder *log, size_t index, acaia_event_kind kind);

/**
 * Whether effect `index` reports this timer reading.
 *
 * @param log       The recorder.
 * @param index     The effect index.
 * @param minutes   Minutes.
 * @param seconds   Seconds.
 * @param tenths    Tenths.
 * @param has_state Whether a state is expected.
 * @param state     The state, when `has_state` is true.
 * @return true when it does.
 */
bool is_timer(const recorder *log, size_t index, uint8_t minutes, uint8_t seconds, uint8_t tenths,
              bool has_state, acaia_timer_state state);

#endif /* ACAIA_TEST_SUPPORT_H */
