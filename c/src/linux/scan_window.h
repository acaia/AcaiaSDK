/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file scan_window.h
 * The timing of the windows of a scan: when a window ends, and what follows it. Independent of
 * D-Bus and of the clock, so that it can be tested alone. Not installed.
 */

#ifndef ACAIA_LINUX_SCAN_WINDOW_H
#define ACAIA_LINUX_SCAN_WINDOW_H

#include <stdbool.h>
#include <stdint.h>

#include "../visibility.h"

#include "acaia/linux.h"

/** The state of a scan. Zero means no scan. */
typedef struct acaia_scan_window {
    bool running;          /**< Whether a scan runs. */
    bool continuous;       /**< Whether a new window follows each window. */
    uint32_t duration_ms;  /**< The length of a window. */
    acaia_time_ms end;     /**< When the current window ends. */
} acaia_scan_window;

/**
 * Checks scan options and resolves the defaults: NULL means a single window of
 * `ACAIA_LINUX_DEFAULT_SCAN_DURATION_MS`, a duration of 0 means that default.
 *
 * @param options  The options, or NULL.
 * @param resolved Receives the options to use.
 * @return true when the options are valid: a duration of at most
 *         `ACAIA_LINUX_MAX_SCAN_DURATION_MS`.
 */
ACAIA_INTERNAL
bool acaia_scan_window_options(const acaia_linux_scan_options *options,
                               acaia_linux_scan_options *resolved);

/**
 * Starts a scan with its first window.
 *
 * @param window  The state.
 * @param options Resolved options.
 * @param now     The current time.
 */
ACAIA_INTERNAL
void acaia_scan_window_start(acaia_scan_window *window, const acaia_linux_scan_options *options,
                             acaia_time_ms now);

/**
 * The time until the current window ends.
 *
 * @param window The state, running.
 * @param now    The current time.
 * @return The time in milliseconds; 0 when the window has ended.
 */
ACAIA_INTERNAL
acaia_time_ms acaia_scan_window_time_left(const acaia_scan_window *window, acaia_time_ms now);

/**
 * Whether a running scan's current window has ended.
 *
 * @param window The state.
 * @param now    The current time.
 * @return true when the window must be read now.
 */
ACAIA_INTERNAL
bool acaia_scan_window_due(const acaia_scan_window *window, acaia_time_ms now);

/**
 * Decides what follows a window that has been read: the next window of a continuous scan, or
 * the end of the scan.
 *
 * @param window The state.
 * @param error  The error of reading the window and of starting the next one, or
 *               `ACAIA_LINUX_OK`. An error ends the scan.
 * @param now    The current time.
 * @return true when the scan has ended: its list is the last.
 */
ACAIA_INTERNAL
bool acaia_scan_window_next(acaia_scan_window *window, acaia_linux_error error,
                            acaia_time_ms now);

/**
 * Ends the scan without a further window.
 *
 * @param window The state.
 */
ACAIA_INTERNAL
void acaia_scan_window_stop(acaia_scan_window *window);

#endif /* ACAIA_LINUX_SCAN_WINDOW_H */
