/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file scan.c
 * The Linux transport: scans for scales in windows, with BlueZ discovery.
 *
 * BlueZ keeps one object per device it hears, with the signal strength (RSSI) of its last
 * advertisement while discovery runs. A window starts discovery, lets it run, then reads the
 * objects once, before it stops discovery, and lists the scales among them that have a signal
 * strength. No advertisement costs any work, and no state outlives the window.
 *
 * ASSUMPTION, NOT VERIFIED ON A REAL BLUEZ: BlueZ drops the RSSI property of its devices when
 * discovery stops, so that only devices heard during a window have one. That is what makes each
 * window's list independent: a continuous scan stops and restarts discovery between windows for
 * that reason. Should BlueZ keep RSSI after discovery stops, a scale that has gone would stay in
 * the lists until BlueZ forgets the device (30 seconds by default). Verify with bluetoothctl
 * (`scan on`, `scan off`, `info <address>`) on the BlueZ versions supported.
 */

#define _POSIX_C_SOURCE 200809L

#include <string.h>

#include "linux_internal.h"

/** What reading the objects of BlueZ at the end of a window found. */
typedef struct scan_reading {
    acaia_linux *handle;   /**< The handle. */
    bool adapter_found;    /**< Whether the adapter in use is still listed. */
    bool adapter_powered;  /**< Whether it is powered. */
} scan_reading;

/**
 * Takes one interface of one object into the list: the adapter's state, or a device of the
 * adapter in use.
 *
 * @param context The reading.
 * @param path    The object path.
 * @param iface   The interface.
 * @param props   Its properties.
 */
static void read_object(void *const context, const char *const path, const char *const iface,
                        const acaia_bluez_props *const props)
{
    scan_reading *const reading = (scan_reading *)context;
    acaia_linux *const handle = reading->handle;
    if (strcmp(iface, BLUEZ_ADAPTER) == 0 && strcmp(path, handle->adapter_path) == 0) {
        reading->adapter_found = true;
        reading->adapter_powered = props->has_powered && props->powered;
        return;
    }
    if (strcmp(iface, BLUEZ_DEVICE) != 0 ||
        !acaia_bluez_path_is_below(path, handle->adapter_path)) {
        return;
    }
    acaia_scan_device device;
    device.address = props->has_address ? props->address : NULL;
    device.name = props->has_name ? props->name : NULL;
    device.has_rssi = props->has_rssi;
    device.rssi = props->rssi;
    acaia_scan_list_offer(&handle->scan_list, &device);
}

/**
 * Reads the scales BlueZ heard into the list of the window.
 *
 * @param handle The handle.
 * @return `ACAIA_LINUX_OK`; `ACAIA_LINUX_BLUETOOTH_POWERED_OFF` or
 *         `ACAIA_LINUX_BLUETOOTH_UNSUPPORTED` when the adapter was switched off or went away;
 *         or the error of the call.
 */
static acaia_linux_error read_scales(acaia_linux *const handle)
{
    scan_reading reading;
    memset(&reading, 0, sizeof(reading));
    reading.handle = handle;
    acaia_scan_list_clear(&handle->scan_list);
    const acaia_linux_error error = acaia_bluez_for_each_object(
        handle, BUS_SHORT_TIMEOUT_US, read_object, &reading, ACAIA_LINUX_BLUETOOTH_UNSUPPORTED);
    if (error != ACAIA_LINUX_OK) {
        return error;
    }
    if (!reading.adapter_found) {
        return ACAIA_LINUX_BLUETOOTH_UNSUPPORTED;
    }
    return reading.adapter_powered ? ACAIA_LINUX_OK : ACAIA_LINUX_BLUETOOTH_POWERED_OFF;
}

/**
 * Asks BlueZ to discover Low Energy devices, and starts discovery.
 *
 * @param handle The handle.
 * @return `ACAIA_LINUX_OK`, or an error.
 */
static acaia_linux_error start_discovery(acaia_linux *const handle)
{
    sd_bus_message *call = NULL;
    int prepared = acaia_bluez_new_call(handle, handle->adapter_path, BLUEZ_ADAPTER,
                                        "SetDiscoveryFilter", &call);
    if (prepared >= 0) {
        prepared = sd_bus_message_append(call, "a{sv}", 1, "Transport", "s", "le");
    }
    const acaia_linux_error filtered = acaia_bluez_send(
        handle, call, prepared, BUS_SHORT_TIMEOUT_US, NULL, ACAIA_LINUX_SYSTEM_ERROR);
    if (filtered != ACAIA_LINUX_OK) {
        return filtered;
    }
    sd_bus_error error = SD_BUS_ERROR_NULL;
    int result = sd_bus_call_method(handle->bus, BLUEZ_SERVICE, handle->adapter_path,
                                    BLUEZ_ADAPTER, "StartDiscovery", &error, NULL, "");
    if (result < 0 && sd_bus_error_has_name(&error, "org.bluez.Error.InProgress")) {
        /* This connection's discovery still runs, from a scan whose StopDiscovery failed. */
        result = 0;
    }
    const acaia_linux_error mapped =
        result < 0 ? acaia_bluez_error(result, &error, ACAIA_LINUX_SYSTEM_ERROR) : ACAIA_LINUX_OK;
    sd_bus_error_free(&error);
    return mapped;
}

/**
 * Stops discovery.
 *
 * @param handle The handle.
 * @return `ACAIA_LINUX_OK`, or the error BlueZ reported.
 */
static acaia_linux_error stop_discovery(acaia_linux *const handle)
{
    return acaia_bluez_call(handle, handle->adapter_path, BLUEZ_ADAPTER, "StopDiscovery",
                            BUS_SHORT_TIMEOUT_US, ACAIA_LINUX_SYSTEM_ERROR);
}

/**
 * Ends the current window: reads its list while discovery still runs, stops discovery so that
 * BlueZ forgets the signal strengths (see the assumption above), and restarts it at once for
 * the next window of a continuous scan.
 *
 * @param handle The handle, with a window due.
 * @return `ACAIA_LINUX_OK`, or the error that ends the scan.
 */
static acaia_linux_error end_window(acaia_linux *const handle)
{
    const acaia_linux_error read = read_scales(handle);
    const acaia_linux_error stopped = stop_discovery(handle);
    if (read != ACAIA_LINUX_OK) {
        return read; /* Says why, when the adapter went away. */
    }
    if (!handle->scan.continuous) {
        /* The list is complete and right even when BlueZ refused to stop; should its
         * discovery still run, the next scan takes it over (see start_discovery). */
        return ACAIA_LINUX_OK;
    }
    /* A next window needs discovery stopped and started again, or its list would not be
     * independent of this one. */
    return stopped != ACAIA_LINUX_OK ? stopped : start_discovery(handle);
}

void acaia_bluez_scan_poll(acaia_linux *const handle)
{
    if (!acaia_scan_window_due(&handle->scan, acaia_linux_now())) {
        return;
    }
    const acaia_linux_error error = end_window(handle);
    acaia_linux_scan_result result;
    memset(&result, 0, sizeof(result));
    result.error = error;
    result.finished = acaia_scan_window_next(&handle->scan, error, acaia_linux_now());
    if (error == ACAIA_LINUX_OK) {
        result.scales = handle->scan_list.scales;
        result.count = handle->scan_list.count;
        result.truncated = handle->scan_list.truncated;
    }
    if (handle->callbacks.scan_result != NULL) {
        /* The list stays in the handle until the next window ends, which cannot happen during
         * the call, so `scales` stays valid even when the callback stops or starts a scan. */
        acaia_bluez_enter_callback(handle);
        handle->callbacks.scan_result(handle->callbacks.context, &result);
        acaia_bluez_leave_callback(handle);
    }
}

acaia_linux_error acaia_linux_scan_start(acaia_linux *const handle,
                                         const acaia_linux_scan_options *const options)
{
    acaia_linux_scan_options resolved;
    if (handle == NULL || !acaia_scan_window_options(options, &resolved)) {
        return ACAIA_LINUX_INVALID_ARGUMENT;
    }
    if (handle->scan.running) {
        return ACAIA_LINUX_SCAN_IN_PROGRESS;
    }
    acaia_linux_error error = acaia_bluez_check_powered(handle, BUS_SHORT_TIMEOUT_US);
    if (error == ACAIA_LINUX_OK) {
        error = start_discovery(handle);
    }
    if (error != ACAIA_LINUX_OK) {
        return error;
    }
    acaia_scan_window_start(&handle->scan, &resolved, acaia_linux_now());
    return ACAIA_LINUX_OK;
}

acaia_linux_error acaia_linux_scan_stop(acaia_linux *const handle)
{
    if (handle == NULL) {
        return ACAIA_LINUX_INVALID_ARGUMENT;
    }
    if (!handle->scan.running) {
        return ACAIA_LINUX_OK;
    }
    acaia_scan_window_stop(&handle->scan);
    return stop_discovery(handle);
}

bool acaia_linux_is_scanning(const acaia_linux *const handle)
{
    return handle != NULL && handle->scan.running;
}
