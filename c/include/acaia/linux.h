/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file linux.h
 * acaia_linux: a Bluetooth Low Energy transport for Linux, through BlueZ on the system D-Bus
 * (sd-bus from libsystemd).
 *
 * The transport scans, connects, delivers notification values, and writes command frames. It
 * does not run the protocol: feed what it delivers to an `acaia_session` (session.h) and write
 * the session's send effects with `acaia_linux_write`.
 *
 * Unlike the core library, the transport allocates memory and performs I/O. One handle serves one
 * connection at a time. A handle is not thread-safe: use it from one thread.
 *
 * ## Event loop
 *
 * Callbacks run only inside `acaia_linux_process`, `acaia_linux_wait`, and
 * `acaia_linux_connect`. Either call `acaia_linux_wait` in a loop, or add `acaia_linux_fd` to
 * your own `poll` set with `acaia_linux_poll_events` and `acaia_linux_timeout_ms`, and call
 * `acaia_linux_process` when it is ready or when the timeout has passed. The transport has no
 * thread: the end of a scan also happens inside `acaia_linux_process`, so a scan that nobody
 * processes does not end.
 *
 * Inside a callback, `acaia_linux_close`, `acaia_linux_connect`, `acaia_linux_process`, and
 * `acaia_linux_wait` do nothing and return `ACAIA_LINUX_BUSY`: note what to do, and do it after
 * the call that ran the callback returns. The other functions may be called from a callback:
 * from `scan_result`, `acaia_linux_scan_stop` ends a continuous scan, and
 * `acaia_linux_scan_start` starts a new scan once the result says `finished`.
 *
 * ## Scanning
 *
 * A scan listens for a window of `duration_ms`, then reports through `scan_result` the list of
 * the scales heard in that window: each scale at most once, strongest signal first. A single
 * scan ends there. A continuous scan starts the next window at once and reports again after it,
 * until `acaia_linux_scan_stop` or an error. The lists of the windows are independent, not
 * cumulative: a scale still in range is in every list, one that has gone is missing from the
 * next, so an application can replace what it shows with each list.
 *
 * BlueZ keeps the devices it hears; at the end of each window the transport reads them once, so
 * no advertisement costs any work, then stops discovery, and restarts it for the next window of
 * a continuous scan. The windows are independent because BlueZ drops the signal strength of its
 * devices when discovery stops.
 */

#ifndef ACAIA_LINUX_H
#define ACAIA_LINUX_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "acaia/common.h"
#include "acaia/model.h"

#ifdef __cplusplus
extern "C" {
#endif

/** What went wrong in the transport. */
typedef enum acaia_linux_error {
    /** No error. */
    ACAIA_LINUX_OK = 0,

    /** Bluetooth is unavailable: no adapter, or BlueZ is not running. */
    ACAIA_LINUX_BLUETOOTH_UNSUPPORTED = 1,

    /** Bluetooth is unavailable: the adapter is powered off. */
    ACAIA_LINUX_BLUETOOTH_POWERED_OFF = 2,

    /** Bluetooth is unavailable: the D-Bus policy or BlueZ refused access. */
    ACAIA_LINUX_BLUETOOTH_UNAUTHORIZED = 3,

    /** BlueZ does not know the scale. Scan again. */
    ACAIA_LINUX_SCALE_NOT_FOUND = 4,

    /** The connection could not be established. */
    ACAIA_LINUX_CONNECTION_FAILED = 5,

    /** The connection, or a write, did not complete in time. */
    ACAIA_LINUX_TIMED_OUT = 6,

    /** The device does not offer a service of the protocol. */
    ACAIA_LINUX_SERVICE_NOT_FOUND = 7,

    /** The connection ended without being asked to, or a write failed. */
    ACAIA_LINUX_CONNECTION_LOST = 8,

    /** A write or a disconnect was asked for without a connection. */
    ACAIA_LINUX_NOT_CONNECTED = 9,

    /** An argument is NULL or malformed, or the handle is already connected. */
    ACAIA_LINUX_INVALID_ARGUMENT = 10,

    /** Another failure of the system: out of memory, or an unexpected D-Bus error. */
    ACAIA_LINUX_SYSTEM_ERROR = 11,

    /** The function was called from inside a callback of the transport, where it cannot run. */
    ACAIA_LINUX_BUSY = 12,

    /** A scan was started while another scan runs. */
    ACAIA_LINUX_SCAN_IN_PROGRESS = 13
} acaia_linux_error;

/** The size of a Bluetooth address string with its NUL: "AA:BB:CC:DD:EE:FF". */
#define ACAIA_LINUX_ADDRESS_SIZE 18

/** The size of the name buffer: a Bluetooth name has at most 248 bytes. */
#define ACAIA_LINUX_NAME_SIZE 249

/** The connection timeout the examples use, in milliseconds. */
#define ACAIA_LINUX_DEFAULT_CONNECT_TIMEOUT_MS 10000u

/** The longest connection timeout `acaia_linux_connect` accepts: one hour. */
#define ACAIA_LINUX_MAX_CONNECT_TIMEOUT_MS 3600000u

/**
 * The length of a scan window when the options give none, in milliseconds. Scales advertise
 * several times a second, so a few seconds hear every scale in range.
 */
#define ACAIA_LINUX_DEFAULT_SCAN_DURATION_MS 5000u

/** The longest scan window `acaia_linux_scan_start` accepts: ten minutes. */
#define ACAIA_LINUX_MAX_SCAN_DURATION_MS 600000u

/**
 * The most scales the list of a scan window holds: 32, about 9 KiB inside the handle. More than
 * a shop counter or a café has in range; when more are heard, the list keeps those with the
 * strongest signal, which are the nearest, and says that it was truncated.
 */
#define ACAIA_LINUX_SCAN_MAX_SCALES 32u

/** A scale found by a scan. */
typedef struct acaia_linux_scale {
    /** The Bluetooth address, such as "AA:BB:CC:DD:EE:FF". Pass it to `acaia_linux_connect`. */
    char address[ACAIA_LINUX_ADDRESS_SIZE];

    /** The advertised name, NUL-terminated. */
    char name[ACAIA_LINUX_NAME_SIZE];

    /** The model the name identifies. Never `ACAIA_MODEL_NONE`. */
    acaia_model model;

    /** Whether the scale gets the heartbeat. Pass it to `acaia_session_init`. */
    bool needs_heartbeat;

    /** The signal strength in dBm, as BlueZ last heard it during the scan. */
    int16_t rssi;
} acaia_linux_scale;

/** How to scan. Zero it, then set what you need, so that later options keep their defaults. */
typedef struct acaia_linux_scan_options {
    /**
     * The length of one scan window in milliseconds, at most `ACAIA_LINUX_MAX_SCAN_DURATION_MS`;
     * 0 means `ACAIA_LINUX_DEFAULT_SCAN_DURATION_MS`.
     */
    uint32_t duration_ms;

    /**
     * false: one window, then the scan ends. true: window after window, each with its own list,
     * until `acaia_linux_scan_stop` or an error.
     */
    bool continuous;
} acaia_linux_scan_options;

/** The list of one scan window. */
typedef struct acaia_linux_scan_result {
    /**
     * The scales heard in the window, strongest signal first, each device at most once. Valid
     * only during the `scan_result` call: copy what you keep.
     */
    const acaia_linux_scale *scales;

    /** The number of entries of `scales`; 0 when `error` is set. */
    size_t count;

    /** Whether more scales were heard than the list holds (`ACAIA_LINUX_SCAN_MAX_SCALES`). */
    bool truncated;

    /** Whether the scan has ended: no further list follows. */
    bool finished;

    /**
     * `ACAIA_LINUX_OK`; or why the scan ended without a list, such as
     * `ACAIA_LINUX_BLUETOOTH_POWERED_OFF` when Bluetooth was switched off during the scan, or
     * `ACAIA_LINUX_BLUETOOTH_UNSUPPORTED` when the adapter or BlueZ went away. `finished` is
     * then true.
     */
    acaia_linux_error error;
} acaia_linux_scan_result;

/** The functions the transport calls. Each may be NULL. */
typedef struct acaia_linux_callbacks {
    /**
     * A scan window has ended: the list of the scales heard in it, or the error that ended the
     * scan.
     *
     * The list holds the supported scales heard advertising in the window. A scale that is
     * connected, to this computer or to another device such as a phone, does not advertise and
     * is not in the list: it is not available to connect.
     *
     * @param context The `context` of these callbacks.
     * @param result  The list. Valid only during the call.
     */
    void (*scan_result)(void *context, const acaia_linux_scan_result *result);

    /**
     * The scale sent a notification. Pass the bytes to `acaia_session_receive`.
     *
     * @param context The `context` of these callbacks.
     * @param bytes   The value. Valid only during the call.
     * @param length  The number of bytes.
     */
    void (*notification)(void *context, const uint8_t *bytes, size_t length);

    /**
     * The connection ended without `acaia_linux_disconnect`: the scale went out of range or
     * was switched off. Close the session.
     *
     * @param context The `context` of these callbacks.
     */
    void (*connection_lost)(void *context);

    /** Passed to every callback. */
    void *context;
} acaia_linux_callbacks;

/** A transport handle. Opaque. */
typedef struct acaia_linux acaia_linux;

/**
 * Opens the system bus and finds the first Bluetooth adapter.
 *
 * @param callbacks The callbacks. Copied.
 * @param handle    Receives the handle. Close it with `acaia_linux_close`.
 * @return `ACAIA_LINUX_OK`; `ACAIA_LINUX_BLUETOOTH_UNSUPPORTED` when BlueZ or an adapter is
 *         missing; `ACAIA_LINUX_BLUETOOTH_UNAUTHORIZED`; `ACAIA_LINUX_INVALID_ARGUMENT`;
 *         `ACAIA_LINUX_SYSTEM_ERROR`.
 */
acaia_linux_error acaia_linux_open(const acaia_linux_callbacks *callbacks, acaia_linux **handle);

/**
 * Stops a scan, disconnects, closes the bus, and frees the handle. Accepts NULL.
 *
 * Inside a callback it does nothing and returns `ACAIA_LINUX_BUSY`, because the handle is still
 * in use: close it after the call that ran the callback returns.
 *
 * @param handle The handle.
 * @return `ACAIA_LINUX_OK`; `ACAIA_LINUX_BUSY` (the handle stays open); or the error of stopping
 *         the scan or disconnecting, when the handle has been freed all the same.
 */
acaia_linux_error acaia_linux_close(acaia_linux *handle);

/**
 * Starts a scan for Bluetooth Low Energy devices. At the end of each window,
 * `acaia_linux_process` or `acaia_linux_wait` calls `scan_result` with the scales heard in it.
 *
 * @param handle  The handle.
 * @param options How to scan, or NULL for a single window of
 *                `ACAIA_LINUX_DEFAULT_SCAN_DURATION_MS`.
 * @return `ACAIA_LINUX_OK`; `ACAIA_LINUX_SCAN_IN_PROGRESS` while another scan runs; a Bluetooth
 *         availability error; `ACAIA_LINUX_INVALID_ARGUMENT` for a duration out of range;
 *         `ACAIA_LINUX_SYSTEM_ERROR`. On an error no scan is running.
 */
acaia_linux_error acaia_linux_scan_start(acaia_linux *handle,
                                         const acaia_linux_scan_options *options);

/**
 * Cancels the scan: no further list is reported. Does nothing when no scan is running.
 *
 * @param handle The handle.
 * @return `ACAIA_LINUX_OK`, or the error BlueZ reported. The scan is over in every case.
 */
acaia_linux_error acaia_linux_scan_stop(acaia_linux *handle);

/**
 * Whether a scan is running.
 *
 * @param handle The handle.
 * @return false when `handle` is NULL.
 */
bool acaia_linux_is_scanning(const acaia_linux *handle);

/**
 * Connects to a scale, waits until its services are resolved, chooses the service of the
 * protocol it offers, and turns notifications on. Cancels a running scan first, because
 * connections are less reliable while scanning. Blocks, running the event loop. Every D-Bus call
 * of the attempt gets the time that remains of `timeout_ms`.
 *
 * When the attempt fails, it asks BlueZ to disconnect the device, which also cancels a
 * connection BlueZ is still trying to make. That step can add up to one second to `timeout_ms`.
 *
 * After it returns `ACAIA_LINUX_OK`, start the session: `acaia_session_start`.
 *
 * @param handle     The handle.
 * @param address    The address from `acaia_linux_scale`.
 * @param timeout_ms The longest time to wait, from 1 to `ACAIA_LINUX_MAX_CONNECT_TIMEOUT_MS`,
 *                   for example `ACAIA_LINUX_DEFAULT_CONNECT_TIMEOUT_MS`.
 * @return `ACAIA_LINUX_OK`; `ACAIA_LINUX_SCALE_NOT_FOUND`; `ACAIA_LINUX_CONNECTION_FAILED`;
 *         `ACAIA_LINUX_TIMED_OUT`; `ACAIA_LINUX_SERVICE_NOT_FOUND`; a Bluetooth availability
 *         error; `ACAIA_LINUX_BUSY` inside a callback; `ACAIA_LINUX_INVALID_ARGUMENT` for a
 *         malformed address, a timeout out of range, or when the handle is already connected.
 */
acaia_linux_error acaia_linux_connect(acaia_linux *handle, const char *address,
                                      uint32_t timeout_ms);

/**
 * Writes a command frame to the write characteristic, as a write without response. Blocks
 * until BlueZ has taken it. For a timer command, call `acaia_session_timer_written` after it
 * returns.
 *
 * @param handle The handle.
 * @param bytes  The frame, `acaia_command::bytes`.
 * @param length The number of bytes, `acaia_command::length`.
 * @return `ACAIA_LINUX_OK`; `ACAIA_LINUX_NOT_CONNECTED`; `ACAIA_LINUX_TIMED_OUT`;
 *         `ACAIA_LINUX_CONNECTION_LOST` when the write failed (disconnect then).
 */
acaia_linux_error acaia_linux_write(acaia_linux *handle, const uint8_t *bytes, size_t length);

/**
 * Turns notifications off and disconnects. No command is needed to end a session.
 *
 * @param handle The handle.
 * @return `ACAIA_LINUX_OK`; `ACAIA_LINUX_NOT_CONNECTED`; or the error BlueZ reported. The
 *         handle is disconnected in every case.
 */
acaia_linux_error acaia_linux_disconnect(acaia_linux *handle);

/**
 * Whether the handle is connected.
 *
 * @param handle The handle.
 * @return false when `handle` is NULL.
 */
bool acaia_linux_is_connected(const acaia_linux *handle);

/**
 * The file descriptor of the bus, for your own `poll` loop.
 *
 * @param handle The handle.
 * @return The descriptor, or -1 when `handle` is NULL.
 */
int acaia_linux_fd(const acaia_linux *handle);

/**
 * The `poll` events to wait for on `acaia_linux_fd`.
 *
 * @param handle The handle.
 * @return POLLIN, possibly with POLLOUT; 0 when `handle` is NULL.
 */
short acaia_linux_poll_events(const acaia_linux *handle);

/**
 * The longest time to wait before calling `acaia_linux_process` even when the descriptor is not
 * ready, for your own `poll` loop.
 *
 * @param handle     The handle.
 * @param timeout_ms Receives the time in milliseconds, or -1 for no limit. While a scan runs, it
 *                   is never later than the end of the scan.
 * @return `ACAIA_LINUX_OK`, or an error.
 */
acaia_linux_error acaia_linux_timeout_ms(const acaia_linux *handle, int *timeout_ms);

/**
 * Handles every message waiting on the bus, and runs the callbacks they cause. Ends a scan window
 * that is due, reports its list through `scan_result`, and starts the next window of a
 * continuous scan.
 *
 * @param handle The handle.
 * @return `ACAIA_LINUX_OK`; `ACAIA_LINUX_BUSY` inside a callback; `ACAIA_LINUX_SYSTEM_ERROR`
 *         when the bus failed. A failed scan is reported through `scan_result`, not here.
 */
acaia_linux_error acaia_linux_process(acaia_linux *handle);

/**
 * The event loop helper: waits for the bus for at most `timeout_ms`, then handles what arrived
 * as `acaia_linux_process` does. While a scan runs, it also wakes up for the end of the scan.
 *
 * @param handle     The handle.
 * @param timeout_ms The longest wait in milliseconds; 0 does not wait; -1 waits without limit.
 * @return As `acaia_linux_process`.
 */
acaia_linux_error acaia_linux_wait(acaia_linux *handle, int timeout_ms);

/**
 * The time of the monotonic clock (`CLOCK_MONOTONIC`) in milliseconds, for the session.
 *
 * @return The time. It wraps after about 49.7 days, which the session handles.
 */
acaia_time_ms acaia_linux_now(void);

/**
 * Describes an error.
 *
 * @param error An error.
 * @return A constant English sentence. Never NULL.
 */
const char *acaia_linux_error_string(acaia_linux_error error);

#ifdef __cplusplus
}
#endif

#endif /* ACAIA_LINUX_H */
