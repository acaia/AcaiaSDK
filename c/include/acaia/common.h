/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file common.h
 * Types shared by every part of the core library: result codes and time.
 */

#ifndef ACAIA_COMMON_H
#define ACAIA_COMMON_H

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/**
 * The result of a core library function.
 *
 * Every function that can fail returns one of these values. `ACAIA_OK` is zero, so
 * `if (result != ACAIA_OK)` checks for any failure.
 */
typedef enum acaia_result {
    /** The function succeeded. */
    ACAIA_OK = 0,

    /** A pointer argument is NULL, or an argument has a value outside its range. */
    ACAIA_ERR_INVALID_ARGUMENT = 1,

    /**
     * The session cannot do this in its current stage: it has not been started, it has been
     * started already, or it is over.
     */
    ACAIA_ERR_INVALID_STATE = 2,

    /** A command was given before the session reported `ACAIA_EVENT_READY`, or after it ended. */
    ACAIA_ERR_NOT_CONNECTED = 3,

    /** A timer command was given for a scale without a timer: Umbra or Umbra Duo. */
    ACAIA_ERR_NO_TIMER = 4,

    /** The queue of timer commands waiting to be sent is full. Try again later. */
    ACAIA_ERR_QUEUE_FULL = 5,

    /** A session function was called from inside the effect callback of the same session. */
    ACAIA_ERR_BUSY = 6
} acaia_result;

/**
 * A point in time in milliseconds, from any monotonic clock.
 *
 * Only differences between two values are used, so the clock can start anywhere and can wrap
 * around after 2^32 ms (about 49.7 days). The library measures each wait as the time elapsed
 * since a stored time, in unsigned arithmetic. That is correct across the wrap for gaps of up to
 * 2^32 - 1 ms, as long as no time given is earlier than one given before.
 */
typedef uint32_t acaia_time_ms;

/**
 * Describes a result code.
 *
 * @param result A result code.
 * @return A constant English sentence. Never NULL.
 */
const char *acaia_result_string(acaia_result result);

#ifdef __cplusplus
}
#endif

#endif /* ACAIA_COMMON_H */
