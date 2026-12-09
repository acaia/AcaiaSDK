/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file loop.c
 * The Linux transport: the event loop helpers and the clock.
 *
 * Besides the bus, the loop drives the end of a running scan: `acaia_linux_process` ends it when
 * its duration has passed, and `acaia_linux_timeout_ms` and `acaia_linux_wait` wake up for it.
 */

#define _POSIX_C_SOURCE 200809L

#include <errno.h>
#include <limits.h>
#include <time.h>

#include "linux_internal.h"

/** The number of milliseconds in a second. */
#define MS_PER_SECOND 1000u

/** The number of nanoseconds in a millisecond. */
#define NS_PER_MS 1000000u

/** The number of microseconds in a millisecond. */
#define US_PER_MS 1000u

/**
 * The shorter of two timeouts in milliseconds, where -1 means no limit.
 *
 * @param first  A timeout.
 * @param second Another timeout.
 * @return The shorter.
 */
static int shorter(const int first, const int second)
{
    if (first < 0) {
        return second;
    }
    return second < 0 || first < second ? first : second;
}

/**
 * The time until the end of a running scan.
 *
 * @param handle The handle.
 * @return The time in milliseconds, or -1 when no scan is running.
 */
static int scan_timeout_ms(const acaia_linux *const handle)
{
    return handle->scan.running
               ? (int)acaia_scan_window_time_left(&handle->scan, acaia_linux_now())
               : -1;
}

int acaia_linux_fd(const acaia_linux *const handle)
{
    return handle == NULL ? -1 : sd_bus_get_fd(handle->bus);
}

short acaia_linux_poll_events(const acaia_linux *const handle)
{
    if (handle == NULL) {
        return 0;
    }
    const int events = sd_bus_get_events(handle->bus);
    return events < 0 ? 0 : (short)events;
}

acaia_linux_error acaia_linux_timeout_ms(const acaia_linux *const handle, int *const timeout_ms)
{
    if (handle == NULL || timeout_ms == NULL) {
        return ACAIA_LINUX_INVALID_ARGUMENT;
    }
    uint64_t deadline_us = 0;
    const int result = sd_bus_get_timeout(handle->bus, &deadline_us);
    if (result < 0) {
        return acaia_bluez_error(result, NULL, ACAIA_LINUX_SYSTEM_ERROR);
    }
    if (deadline_us == UINT64_MAX) {
        *timeout_ms = scan_timeout_ms(handle);
        return ACAIA_LINUX_OK;
    }
    struct timespec now;
    if (clock_gettime(CLOCK_MONOTONIC, &now) != 0) {
        return ACAIA_LINUX_SYSTEM_ERROR;
    }
    const uint64_t now_us = (uint64_t)now.tv_sec * MS_PER_SECOND * US_PER_MS +
                            (uint64_t)now.tv_nsec / MS_PER_SECOND;
    const uint64_t left_ms =
        deadline_us > now_us ? (deadline_us - now_us + US_PER_MS - 1u) / US_PER_MS : 0u;
    *timeout_ms = shorter(left_ms > (uint64_t)INT_MAX ? INT_MAX : (int)left_ms,
                          scan_timeout_ms(handle));
    return ACAIA_LINUX_OK;
}

acaia_linux_error acaia_linux_process(acaia_linux *const handle)
{
    if (handle == NULL) {
        return ACAIA_LINUX_INVALID_ARGUMENT;
    }
    if (acaia_bluez_in_callback(handle)) {
        return ACAIA_LINUX_BUSY;
    }
    int result = 0;
    do {
        result = sd_bus_process(handle->bus, NULL);
    } while (result > 0);
    if (result < 0) {
        return acaia_bluez_error(result, NULL, ACAIA_LINUX_SYSTEM_ERROR);
    }
    acaia_bluez_scan_poll(handle);
    return ACAIA_LINUX_OK;
}

acaia_linux_error acaia_linux_wait(acaia_linux *const handle, const int timeout_ms)
{
    acaia_linux_error error = acaia_linux_process(handle);
    if (error != ACAIA_LINUX_OK || timeout_ms == 0) {
        return error;
    }
    const int wake_ms = shorter(timeout_ms, scan_timeout_ms(handle));
    const uint64_t timeout_us = wake_ms < 0 ? UINT64_MAX : (uint64_t)wake_ms * US_PER_MS;
    const int result = sd_bus_wait(handle->bus, timeout_us);
    if (result < 0 && result != -EINTR) {
        return acaia_bluez_error(result, NULL, ACAIA_LINUX_SYSTEM_ERROR);
    }
    return acaia_linux_process(handle);
}

acaia_time_ms acaia_linux_now(void)
{
    struct timespec now;
    if (clock_gettime(CLOCK_MONOTONIC, &now) != 0) {
        return 0u; /* CLOCK_MONOTONIC is always available on Linux. */
    }
    const uint64_t milliseconds =
        (uint64_t)now.tv_sec * MS_PER_SECOND + (uint64_t)now.tv_nsec / NS_PER_MS;
    return (acaia_time_ms)milliseconds;
}
