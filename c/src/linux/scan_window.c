/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file scan_window.c
 * The timing of the windows of a scan.
 */

#include "scan_window.h"

bool acaia_scan_window_options(const acaia_linux_scan_options *const options,
                               acaia_linux_scan_options *const resolved)
{
    resolved->duration_ms = ACAIA_LINUX_DEFAULT_SCAN_DURATION_MS;
    resolved->continuous = false;
    if (options == NULL) {
        return true;
    }
    if (options->duration_ms > ACAIA_LINUX_MAX_SCAN_DURATION_MS) {
        return false;
    }
    if (options->duration_ms > 0u) {
        resolved->duration_ms = options->duration_ms;
    }
    resolved->continuous = options->continuous;
    return true;
}

void acaia_scan_window_start(acaia_scan_window *const window,
                             const acaia_linux_scan_options *const options,
                             const acaia_time_ms now)
{
    window->running = true;
    window->continuous = options->continuous;
    window->duration_ms = options->duration_ms;
    window->end = now + options->duration_ms;
}

acaia_time_ms acaia_scan_window_time_left(const acaia_scan_window *const window,
                                          const acaia_time_ms now)
{
    const acaia_time_ms left = (acaia_time_ms)(window->end - now);
    /* The end is never further away than one window, so a larger difference has wrapped: the
     * end has passed. */
    return left > window->duration_ms ? 0u : left;
}

bool acaia_scan_window_due(const acaia_scan_window *const window, const acaia_time_ms now)
{
    return window->running && acaia_scan_window_time_left(window, now) == 0u;
}

bool acaia_scan_window_next(acaia_scan_window *const window, const acaia_linux_error error,
                            const acaia_time_ms now)
{
    if (error != ACAIA_LINUX_OK || !window->continuous) {
        window->running = false;
        return true;
    }
    window->end = now + window->duration_ms;
    return false;
}

void acaia_scan_window_stop(acaia_scan_window *const window)
{
    window->running = false;
}
