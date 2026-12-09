/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file connect.c
 * The Linux transport: connecting, choosing the GATT service, notifications, writes, and
 * disconnecting.
 *
 * Every D-Bus call of a connection attempt gets the time that remains of the attempt's timeout,
 * and a failed attempt always asks BlueZ to disconnect, which also cancels a pending connection.
 */

#define _POSIX_C_SOURCE 200809L

#include <ctype.h>
#include <stdio.h>
#include <string.h>
#include <strings.h>

#include "acaia/model.h"
#include "linux_internal.h"

/** The number of characters of a Bluetooth address string. */
#define ADDRESS_LENGTH 17u

/** The longest time a write may take, in microseconds. */
#define WRITE_TIMEOUT_US 2000000u

/** The number of microseconds in a millisecond. */
#define US_PER_MS 1000u

/** The longest time the cancellation of a failed connection attempt may take. */
#define CANCEL_TIMEOUT_US 1000000u

/** What the search for the GATT service and characteristics has found. */
typedef struct gatt_search {
    /** The device whose objects are searched. */
    const char *device_path;

    /** The index of the best service found in the table of the protocol, or -1. */
    int service_index;

    /** The object path of that service. */
    char service_path[OBJECT_PATH_SIZE];

    /** The object path of the notify characteristic, or empty. */
    char notify_path[OBJECT_PATH_SIZE];

    /** The object path of the write characteristic, or empty. */
    char write_path[OBJECT_PATH_SIZE];
} gatt_search;

void acaia_bluez_connection_reset(acaia_linux *const handle)
{
    handle->connected = false;
    handle->link_up = false;
    handle->resolved = false;
    handle->device_slot = sd_bus_slot_unref(handle->device_slot);
    handle->notify_slot = sd_bus_slot_unref(handle->notify_slot);
    handle->notify_path[0] = '\0';
    handle->write_path[0] = '\0';
}

/**
 * Whether a string is a Bluetooth address: six pairs of hexadecimal digits separated by colons.
 *
 * @param address The string.
 * @return true when it is.
 */
static bool is_address(const char *const address)
{
    if (strlen(address) != ADDRESS_LENGTH) {
        return false;
    }
    for (size_t index = 0; index < ADDRESS_LENGTH; index++) {
        const bool separator = index % 3u == 2u;
        const unsigned char character = (unsigned char)address[index];
        if (separator ? character != ':' : !isxdigit(character)) {
            return false;
        }
    }
    return true;
}

/**
 * Handles PropertiesChanged of the connected device: follows Connected and ServicesResolved,
 * and reports a lost connection.
 *
 * @param message   The signal.
 * @param userdata  The handle.
 * @param ret_error Unused.
 * @return 0, or a negative errno when the signal could not be read.
 */
static int on_device_changed(sd_bus_message *const message, void *const userdata,
                             sd_bus_error *const ret_error)
{
    acaia_linux *const handle = (acaia_linux *)userdata;
    const char *iface = NULL;
    acaia_bluez_props props;
    (void)ret_error;
    int result = sd_bus_message_read(message, "s", &iface);
    if (result < 0 || strcmp(iface, BLUEZ_DEVICE) != 0) {
        return result < 0 ? result : 0;
    }
    result = acaia_bluez_read_props(message, &props);
    if (result < 0) {
        return result;
    }
    if (props.has_resolved) {
        handle->resolved = props.resolved;
    }
    if (props.has_connected) {
        handle->link_up = props.connected;
    }
    if (props.has_connected && !props.connected && handle->connected) {
        acaia_bluez_connection_reset(handle);
        if (handle->callbacks.connection_lost != NULL) {
            acaia_bluez_enter_callback(handle);
            handle->callbacks.connection_lost(handle->callbacks.context);
            acaia_bluez_leave_callback(handle);
        }
    }
    return 0;
}

/**
 * Handles PropertiesChanged of the notify characteristic: delivers each new value.
 *
 * @param message   The signal.
 * @param userdata  The handle.
 * @param ret_error Unused.
 * @return 0, or a negative errno when the signal could not be read.
 */
static int on_value_changed(sd_bus_message *const message, void *const userdata,
                            sd_bus_error *const ret_error)
{
    acaia_linux *const handle = (acaia_linux *)userdata;
    const char *iface = NULL;
    acaia_bluez_props props;
    (void)ret_error;
    int result = sd_bus_message_read(message, "s", &iface);
    if (result < 0 || strcmp(iface, BLUEZ_GATT_CHARACTERISTIC) != 0) {
        return result < 0 ? result : 0;
    }
    result = acaia_bluez_read_props(message, &props);
    if (result < 0) {
        return result;
    }
    if (props.has_value && handle->connected && handle->callbacks.notification != NULL) {
        acaia_bluez_enter_callback(handle);
        handle->callbacks.notification(handle->callbacks.context, props.value,
                                       props.value_length);
        acaia_bluez_leave_callback(handle);
    }
    return 0;
}

/**
 * The time left of a connection attempt, for the timeout of its next D-Bus call.
 *
 * @param deadline The end of the attempt, from `acaia_linux_now`.
 * @param left_us  Receives the time left in microseconds.
 * @return `ACAIA_LINUX_OK`, or `ACAIA_LINUX_TIMED_OUT` when no time is left. A timeout of zero
 *         would ask sd-bus for its default of 25 seconds, so it is never passed on.
 */
static acaia_linux_error time_left(const acaia_time_ms deadline, uint64_t *const left_us)
{
    /* The timeout is at most ACAIA_LINUX_MAX_CONNECT_TIMEOUT_MS, so a difference beyond it means
     * that the deadline has passed and the subtraction wrapped. */
    const acaia_time_ms left_ms = (acaia_time_ms)(deadline - acaia_linux_now());
    if (left_ms == 0u || left_ms > ACAIA_LINUX_MAX_CONNECT_TIMEOUT_MS) {
        *left_us = 0u;
        return ACAIA_LINUX_TIMED_OUT;
    }
    *left_us = (uint64_t)left_ms * US_PER_MS;
    return ACAIA_LINUX_OK;
}

/**
 * Runs the event loop until the device has resolved its services, the link drops, or the
 * deadline passes.
 *
 * @param handle   The handle.
 * @param deadline The deadline.
 * @return `ACAIA_LINUX_OK`, `ACAIA_LINUX_TIMED_OUT`, or `ACAIA_LINUX_CONNECTION_FAILED` when
 *         the link dropped.
 */
static acaia_linux_error wait_for_services(acaia_linux *const handle,
                                           const acaia_time_ms deadline)
{
    while (!(handle->link_up && handle->resolved)) {
        uint64_t left_us = 0;
        if (!handle->link_up) {
            return ACAIA_LINUX_CONNECTION_FAILED;
        }
        acaia_linux_error error = time_left(deadline, &left_us);
        if (error == ACAIA_LINUX_OK) {
            error = acaia_linux_wait(handle, (int)(left_us / US_PER_MS) + 1);
        }
        if (error != ACAIA_LINUX_OK) {
            return error;
        }
    }
    return ACAIA_LINUX_OK;
}

/**
 * Opens the link to the device and waits until its services are resolved.
 *
 * @param handle   The handle, with `device_path` set.
 * @param deadline When to give up.
 * @return `ACAIA_LINUX_OK`, or an error.
 */
static acaia_linux_error open_link(acaia_linux *const handle, const acaia_time_ms deadline)
{
    acaia_bluez_props props;
    uint64_t left_us = 0;
    acaia_linux_error error = time_left(deadline, &left_us);
    if (error == ACAIA_LINUX_OK) {
        error = acaia_bluez_get_all(handle, handle->device_path, BLUEZ_DEVICE, left_us, &props,
                                    ACAIA_LINUX_CONNECTION_FAILED);
    }
    if (error != ACAIA_LINUX_OK) {
        return error;
    }
    handle->link_up = props.has_connected && props.connected;
    handle->resolved = props.has_resolved && props.resolved;
    const int result = sd_bus_match_signal(handle->bus, &handle->device_slot, BLUEZ_SERVICE,
                                           handle->device_path, DBUS_PROPERTIES,
                                           "PropertiesChanged", on_device_changed, handle);
    if (result < 0) {
        return acaia_bluez_error(result, NULL, ACAIA_LINUX_SYSTEM_ERROR);
    }
    if (!handle->link_up) {
        error = time_left(deadline, &left_us);
        if (error == ACAIA_LINUX_OK) {
            error = acaia_bluez_call(handle, handle->device_path, BLUEZ_DEVICE, "Connect", left_us,
                                     ACAIA_LINUX_CONNECTION_FAILED);
        }
        if (error != ACAIA_LINUX_OK) {
            return error;
        }
        handle->link_up = true;
    }
    return wait_for_services(handle, deadline);
}

/**
 * Notes a GATT service of the protocol below the device, preferring the earliest in the table.
 *
 * @param context The search.
 * @param path    The object path.
 * @param iface   The interface.
 * @param props   Its properties.
 */
static void find_service(void *const context, const char *const path, const char *const iface,
                         const acaia_bluez_props *const props)
{
    gatt_search *const search = (gatt_search *)context;
    if (strcmp(iface, BLUEZ_GATT_SERVICE) != 0 || !props->has_uuid ||
        !acaia_bluez_path_is_below(path, search->device_path)) {
        return;
    }
    for (int index = 0; index < ACAIA_GATT_SERVICE_COUNT; index++) {
        const acaia_gatt_service *const service = acaia_gatt_service_at((size_t)index);
        if (service != NULL && strcasecmp(props->uuid, service->service) == 0 &&
            (search->service_index < 0 || index < search->service_index)) {
            search->service_index = index;
            acaia_bluez_copy_string(search->service_path, sizeof(search->service_path), path);
        }
    }
}

/**
 * Notes the notify and write characteristics of the chosen service.
 *
 * @param context The search.
 * @param path    The object path.
 * @param iface   The interface.
 * @param props   Its properties.
 */
static void find_characteristics(void *const context, const char *const path,
                                 const char *const iface, const acaia_bluez_props *const props)
{
    gatt_search *const search = (gatt_search *)context;
    if (strcmp(iface, BLUEZ_GATT_CHARACTERISTIC) != 0 || !props->has_uuid ||
        !acaia_bluez_path_is_below(path, search->service_path)) {
        return;
    }
    const acaia_gatt_service *const service = acaia_gatt_service_at((size_t)search->service_index);
    if (strcasecmp(props->uuid, service->notify) == 0) {
        acaia_bluez_copy_string(search->notify_path, sizeof(search->notify_path), path);
    }
    if (strcasecmp(props->uuid, service->write) == 0) {
        acaia_bluez_copy_string(search->write_path, sizeof(search->write_path), path);
    }
}

/**
 * Walks the objects of BlueZ within the time left of the attempt.
 *
 * @param handle   The handle.
 * @param deadline The end of the attempt.
 * @param fn       Called for each interface of each object.
 * @param search   Passed to `fn`.
 * @return `ACAIA_LINUX_OK`, or an error.
 */
static acaia_linux_error search_objects(acaia_linux *const handle, const acaia_time_ms deadline,
                                        const acaia_bluez_object_fn fn, gatt_search *const search)
{
    uint64_t left_us = 0;
    const acaia_linux_error error = time_left(deadline, &left_us);
    if (error != ACAIA_LINUX_OK) {
        return error;
    }
    return acaia_bluez_for_each_object(handle, left_us, fn, search,
                                       ACAIA_LINUX_CONNECTION_FAILED);
}

/**
 * Chooses the GATT service of the protocol that the device offers, by discovery and not by
 * name, and finds its characteristics.
 *
 * @param handle   The handle, with `device_path` set.
 * @param deadline The end of the attempt.
 * @return `ACAIA_LINUX_OK`, `ACAIA_LINUX_SERVICE_NOT_FOUND`, or another error.
 */
static acaia_linux_error choose_service(acaia_linux *const handle, const acaia_time_ms deadline)
{
    gatt_search search;
    memset(&search, 0, sizeof(search));
    search.device_path = handle->device_path;
    search.service_index = -1;
    acaia_linux_error error = search_objects(handle, deadline, find_service, &search);
    if (error != ACAIA_LINUX_OK) {
        return error;
    }
    if (search.service_index < 0) {
        return ACAIA_LINUX_SERVICE_NOT_FOUND;
    }
    error = search_objects(handle, deadline, find_characteristics, &search);
    if (error != ACAIA_LINUX_OK) {
        return error;
    }
    if (search.notify_path[0] == '\0' || search.write_path[0] == '\0') {
        return ACAIA_LINUX_SERVICE_NOT_FOUND;
    }
    acaia_bluez_copy_string(handle->notify_path, sizeof(handle->notify_path), search.notify_path);
    acaia_bluez_copy_string(handle->write_path, sizeof(handle->write_path), search.write_path);
    return ACAIA_LINUX_OK;
}

/**
 * Subscribes to the values of the notify characteristic and turns notifications on.
 *
 * @param handle   The handle, with `notify_path` set.
 * @param deadline The end of the attempt.
 * @return `ACAIA_LINUX_OK`, or an error.
 */
static acaia_linux_error start_notifications(acaia_linux *const handle,
                                             const acaia_time_ms deadline)
{
    uint64_t left_us = 0;
    const int result = sd_bus_match_signal(handle->bus, &handle->notify_slot, BLUEZ_SERVICE,
                                           handle->notify_path, DBUS_PROPERTIES,
                                           "PropertiesChanged", on_value_changed, handle);
    if (result < 0) {
        return acaia_bluez_error(result, NULL, ACAIA_LINUX_SYSTEM_ERROR);
    }
    const acaia_linux_error error = time_left(deadline, &left_us);
    if (error != ACAIA_LINUX_OK) {
        return error;
    }
    return acaia_bluez_call(handle, handle->notify_path, BLUEZ_GATT_CHARACTERISTIC, "StartNotify",
                            left_us, ACAIA_LINUX_CONNECTION_FAILED);
}

/**
 * Sets `device_path` from an address: the adapter path, then dev_ and the address with
 * underscores.
 *
 * @param handle  The handle.
 * @param address A valid address.
 * @return `ACAIA_LINUX_OK`, or `ACAIA_LINUX_SYSTEM_ERROR` when the path does not fit.
 */
static acaia_linux_error set_device_path(acaia_linux *const handle, const char *const address)
{
    const int written = snprintf(handle->device_path, sizeof(handle->device_path), "%s/dev_%s",
                                 handle->adapter_path, address);
    if (written < 0 || (size_t)written >= sizeof(handle->device_path)) {
        return ACAIA_LINUX_SYSTEM_ERROR;
    }
    for (char *at = handle->device_path + strlen(handle->adapter_path); *at != '\0'; at++) {
        *at = *at == ':' ? '_' : *at;
    }
    return ACAIA_LINUX_OK;
}

/**
 * Ends a failed connection attempt: asks BlueZ to disconnect the device, which also cancels a
 * connection BlueZ is still trying to make, so that no link comes up later without an owner.
 *
 * @param handle The handle, with `device_path` set.
 */
static void abandon_link(acaia_linux *const handle)
{
    acaia_bluez_connection_reset(handle);
    if (acaia_bluez_call(handle, handle->device_path, BLUEZ_DEVICE, "Disconnect",
                         CANCEL_TIMEOUT_US, ACAIA_LINUX_SYSTEM_ERROR) != ACAIA_LINUX_OK) {
        /* There was no link and no attempt to cancel, or BlueZ is gone. The caller reports why
         * the attempt failed, which is the error that matters. */
        handle->link_up = false;
    }
}

/**
 * Runs the steps of a connection attempt after the checks.
 *
 * @param handle   The handle, with `device_path` set.
 * @param deadline The end of the attempt.
 * @return `ACAIA_LINUX_OK`, or the error of the step that failed.
 */
static acaia_linux_error attempt(acaia_linux *const handle, const acaia_time_ms deadline)
{
    acaia_linux_error error = open_link(handle, deadline);
    if (error == ACAIA_LINUX_OK) {
        error = choose_service(handle, deadline);
    }
    if (error == ACAIA_LINUX_OK) {
        error = start_notifications(handle, deadline);
    }
    return error;
}

acaia_linux_error acaia_linux_connect(acaia_linux *const handle, const char *const address,
                                      const uint32_t timeout_ms)
{
    if (handle == NULL) {
        return ACAIA_LINUX_INVALID_ARGUMENT;
    }
    if (acaia_bluez_in_callback(handle)) {
        return ACAIA_LINUX_BUSY;
    }
    if (address == NULL || !is_address(address) || handle->connected || timeout_ms == 0u ||
        timeout_ms > ACAIA_LINUX_MAX_CONNECT_TIMEOUT_MS) {
        return ACAIA_LINUX_INVALID_ARGUMENT;
    }
    const acaia_time_ms deadline = acaia_linux_now() + timeout_ms;
    uint64_t left_us = 0;
    acaia_linux_error error = acaia_linux_scan_stop(handle);
    if (error == ACAIA_LINUX_OK) {
        error = time_left(deadline, &left_us);
    }
    if (error == ACAIA_LINUX_OK) {
        error = acaia_bluez_check_powered(handle, left_us);
    }
    if (error == ACAIA_LINUX_OK) {
        error = set_device_path(handle, address);
    }
    if (error != ACAIA_LINUX_OK) {
        return error;
    }
    error = attempt(handle, deadline);
    if (error != ACAIA_LINUX_OK) {
        abandon_link(handle);
        return error;
    }
    handle->connected = true;
    return ACAIA_LINUX_OK;
}

acaia_linux_error acaia_linux_write(acaia_linux *const handle, const uint8_t *const bytes,
                                    const size_t length)
{
    if (handle == NULL || bytes == NULL || length == 0u) {
        return ACAIA_LINUX_INVALID_ARGUMENT;
    }
    if (!handle->connected) {
        return ACAIA_LINUX_NOT_CONNECTED;
    }
    sd_bus_message *call = NULL;
    int prepared = acaia_bluez_new_call(handle, handle->write_path, BLUEZ_GATT_CHARACTERISTIC,
                                        "WriteValue", &call);
    if (prepared >= 0) {
        prepared = sd_bus_message_append_array(call, 'y', bytes, length);
    }
    if (prepared >= 0) {
        prepared = sd_bus_message_append(call, "a{sv}", 1, "type", "s", "command");
    }
    return acaia_bluez_send(handle, call, prepared, WRITE_TIMEOUT_US, NULL,
                            ACAIA_LINUX_CONNECTION_LOST);
}

acaia_linux_error acaia_linux_disconnect(acaia_linux *const handle)
{
    if (handle == NULL) {
        return ACAIA_LINUX_INVALID_ARGUMENT;
    }
    if (!handle->connected) {
        return ACAIA_LINUX_NOT_CONNECTED;
    }
    const acaia_linux_error stop =
        acaia_bluez_call(handle, handle->notify_path, BLUEZ_GATT_CHARACTERISTIC, "StopNotify",
                         BUS_SHORT_TIMEOUT_US, ACAIA_LINUX_SYSTEM_ERROR);
    acaia_bluez_connection_reset(handle);
    const acaia_linux_error disconnect =
        acaia_bluez_call(handle, handle->device_path, BLUEZ_DEVICE, "Disconnect",
                         BUS_SHORT_TIMEOUT_US, ACAIA_LINUX_SYSTEM_ERROR);
    return disconnect != ACAIA_LINUX_OK ? disconnect : stop;
}

bool acaia_linux_is_connected(const acaia_linux *const handle)
{
    return handle != NULL && handle->connected;
}
