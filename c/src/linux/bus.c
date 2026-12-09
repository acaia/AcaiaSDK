/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file bus.c
 * The Linux transport: opening and closing the handle, calling BlueZ, reading its objects and
 * properties, and converting D-Bus errors.
 */

#define _POSIX_C_SOURCE 200809L

#include <errno.h>
#include <stdlib.h>
#include <string.h>

#include "linux_internal.h"

/** One D-Bus error name and the transport error it means. */
typedef struct error_name {
    /** The D-Bus error name. */
    const char *name;

    /** The transport error. */
    acaia_linux_error error;
} error_name;

/** D-Bus error names with a meaning of their own, whatever the call. */
static const error_name error_names[] = {
    { "org.freedesktop.DBus.Error.AccessDenied", ACAIA_LINUX_BLUETOOTH_UNAUTHORIZED },
    { "org.freedesktop.DBus.Error.InteractiveAuthorizationRequired",
      ACAIA_LINUX_BLUETOOTH_UNAUTHORIZED },
    { "org.bluez.Error.NotAuthorized", ACAIA_LINUX_BLUETOOTH_UNAUTHORIZED },
    { "org.bluez.Error.NotPermitted", ACAIA_LINUX_BLUETOOTH_UNAUTHORIZED },
    { "org.freedesktop.DBus.Error.ServiceUnknown", ACAIA_LINUX_BLUETOOTH_UNSUPPORTED },
    { "org.freedesktop.DBus.Error.NameHasNoOwner", ACAIA_LINUX_BLUETOOTH_UNSUPPORTED },
    { "org.bluez.Error.NotReady", ACAIA_LINUX_BLUETOOTH_POWERED_OFF },
    { "org.freedesktop.DBus.Error.NoReply", ACAIA_LINUX_TIMED_OUT },
    { "org.freedesktop.DBus.Error.Timeout", ACAIA_LINUX_TIMED_OUT },
    { "org.freedesktop.DBus.Error.TimedOut", ACAIA_LINUX_TIMED_OUT },
    { "org.freedesktop.DBus.Error.NoMemory", ACAIA_LINUX_SYSTEM_ERROR },
};

/** D-Bus error names that mean an unknown device while connecting. */
static const char *const missing_object_names[] = {
    "org.freedesktop.DBus.Error.UnknownObject",
    "org.freedesktop.DBus.Error.UnknownMethod",
    "org.bluez.Error.DoesNotExist",
};

/**
 * Converts a D-Bus error name to a transport error.
 *
 * @param error    The D-Bus error, set.
 * @param fallback The error of the call.
 * @param mapped   Receives the error when the name has a meaning of its own.
 * @return true when `mapped` was set.
 */
static bool error_from_name(const sd_bus_error *const error, const acaia_linux_error fallback,
                            acaia_linux_error *const mapped)
{
    for (size_t index = 0; index < sizeof(error_names) / sizeof(error_names[0]); index++) {
        if (sd_bus_error_has_name(error, error_names[index].name)) {
            *mapped = error_names[index].error;
            return true;
        }
    }
    for (size_t index = 0; index < sizeof(missing_object_names) / sizeof(char *); index++) {
        if (fallback == ACAIA_LINUX_CONNECTION_FAILED &&
            sd_bus_error_has_name(error, missing_object_names[index])) {
            *mapped = ACAIA_LINUX_SCALE_NOT_FOUND;
            return true;
        }
    }
    return false;
}

acaia_linux_error acaia_bluez_error(const int result, const sd_bus_error *const error,
                                    const acaia_linux_error fallback)
{
    acaia_linux_error mapped = fallback;
    if (error != NULL && sd_bus_error_is_set(error) && error_from_name(error, fallback, &mapped)) {
        return mapped;
    }
    switch (-result) {
    case ETIMEDOUT:
        return ACAIA_LINUX_TIMED_OUT;
    case EACCES:
    case EPERM:
        return ACAIA_LINUX_BLUETOOTH_UNAUTHORIZED;
    case ENOMEM:
        return ACAIA_LINUX_SYSTEM_ERROR;
    default:
        return fallback;
    }
}

const char *acaia_linux_error_string(const acaia_linux_error error)
{
    switch (error) {
    case ACAIA_LINUX_OK:
        return "No error.";
    case ACAIA_LINUX_BLUETOOTH_UNSUPPORTED:
        return "Bluetooth is not available: no adapter was found, or BlueZ is not running.";
    case ACAIA_LINUX_BLUETOOTH_POWERED_OFF:
        return "Bluetooth is switched off.";
    case ACAIA_LINUX_BLUETOOTH_UNAUTHORIZED:
        return "This program is not allowed to use Bluetooth.";
    case ACAIA_LINUX_SCALE_NOT_FOUND:
        return "The scale was not found. Scan again.";
    case ACAIA_LINUX_CONNECTION_FAILED:
        return "The connection to the scale could not be established.";
    case ACAIA_LINUX_TIMED_OUT:
        return "The scale did not answer in time.";
    case ACAIA_LINUX_SERVICE_NOT_FOUND:
        return "The device does not offer the service of an Acaia scale.";
    case ACAIA_LINUX_CONNECTION_LOST:
        return "The connection to the scale was lost.";
    case ACAIA_LINUX_NOT_CONNECTED:
        return "The scale is not connected.";
    case ACAIA_LINUX_INVALID_ARGUMENT:
        return "An argument is missing or malformed, or the scale is already connected.";
    case ACAIA_LINUX_BUSY:
        return "The function cannot be called from inside a callback of the transport.";
    case ACAIA_LINUX_SCAN_IN_PROGRESS:
        return "A scan is already running.";
    case ACAIA_LINUX_SYSTEM_ERROR:
    default:
        return "A system error occurred.";
    }
}

void acaia_bluez_copy_string(char *const destination, const size_t size, const char *const source)
{
    if (size == 0u) {
        return;
    }
    const size_t length = strlen(source);
    const size_t copied = length < size ? length : size - 1u;
    memcpy(destination, source, copied);
    destination[copied] = '\0';
}

bool acaia_bluez_path_is_below(const char *const path, const char *const parent)
{
    const size_t length = strlen(parent);
    return strncmp(path, parent, length) == 0 && (path[length] == '\0' || path[length] == '/');
}

void acaia_bluez_enter_callback(acaia_linux *const handle)
{
    handle->callback_depth++;
}

void acaia_bluez_leave_callback(acaia_linux *const handle)
{
    handle->callback_depth--;
}

bool acaia_bluez_in_callback(const acaia_linux *const handle)
{
    return handle->callback_depth > 0u;
}

int acaia_bluez_new_call(acaia_linux *const handle, const char *const path,
                         const char *const iface, const char *const member,
                         sd_bus_message **const call)
{
    *call = NULL;
    return sd_bus_message_new_method_call(handle->bus, call, BLUEZ_SERVICE, path, iface, member);
}

acaia_linux_error acaia_bluez_send(acaia_linux *const handle, sd_bus_message *const call,
                                   const int prepared, const uint64_t timeout_us,
                                   sd_bus_message **const reply,
                                   const acaia_linux_error fallback)
{
    sd_bus_error error = SD_BUS_ERROR_NULL;
    sd_bus_message *answer = NULL;
    int result = prepared;
    if (result >= 0) {
        result = sd_bus_call(handle->bus, call, timeout_us, &error, &answer);
    }
    const acaia_linux_error mapped =
        result < 0 ? acaia_bluez_error(result, &error, fallback) : ACAIA_LINUX_OK;
    sd_bus_error_free(&error);
    sd_bus_message_unref(call);
    if (reply != NULL && mapped == ACAIA_LINUX_OK) {
        *reply = answer;
    } else {
        sd_bus_message_unref(answer);
    }
    return mapped;
}

/**
 * Reads a variant that holds a string into a buffer.
 *
 * @param message     The message, positioned at the variant.
 * @param destination The buffer.
 * @param size        Its size.
 * @return 0, or a negative errno.
 */
static int read_string_variant(sd_bus_message *const message, char *const destination,
                               const size_t size)
{
    const char *text = NULL;
    int result = sd_bus_message_enter_container(message, 'v', "s");
    if (result < 0) {
        return result;
    }
    result = sd_bus_message_read(message, "s", &text);
    if (result < 0) {
        return result;
    }
    acaia_bluez_copy_string(destination, size, text);
    return sd_bus_message_exit_container(message);
}

/**
 * Reads a variant that holds a basic value.
 *
 * @param message The message, positioned at the variant.
 * @param type    The D-Bus type of the value, such as "b".
 * @param value   Receives the value.
 * @return 0, or a negative errno.
 */
static int read_basic_variant(sd_bus_message *const message, const char *const type,
                              void *const value)
{
    int result = sd_bus_message_enter_container(message, 'v', type);
    if (result < 0) {
        return result;
    }
    result = sd_bus_message_read_basic(message, type[0], value);
    if (result < 0) {
        return result;
    }
    return sd_bus_message_exit_container(message);
}

/**
 * Reads a variant that holds a byte array. The bytes stay in the message.
 *
 * @param message The message, positioned at the variant.
 * @param props   Receives the bytes.
 * @return 0, or a negative errno.
 */
static int read_bytes_variant(sd_bus_message *const message, acaia_bluez_props *const props)
{
    const void *bytes = NULL;
    size_t length = 0;
    int result = sd_bus_message_enter_container(message, 'v', "ay");
    if (result < 0) {
        return result;
    }
    result = sd_bus_message_read_array(message, 'y', &bytes, &length);
    if (result < 0) {
        return result;
    }
    props->has_value = true;
    props->value = (const uint8_t *)bytes;
    props->value_length = length;
    return sd_bus_message_exit_container(message);
}

/**
 * Reads a boolean variant into a flag pair.
 *
 * @param message The message, positioned at the variant.
 * @param has     Set to true when the value was read.
 * @param value   Receives the value.
 * @return 0, or a negative errno.
 */
static int read_bool_variant(sd_bus_message *const message, bool *const has, bool *const value)
{
    int flag = 0;
    const int result = read_basic_variant(message, "b", &flag);
    *has = result >= 0;
    *value = flag != 0;
    return result;
}

/**
 * Reads a string property: Name, Address, or UUID.
 *
 * @param message The message, positioned at the variant.
 * @param key     The property name.
 * @param props   Receives the value.
 * @return 1 when the key was one of them, 0 when not, or a negative errno.
 */
static int read_string_property(sd_bus_message *const message, const char *const key,
                                acaia_bluez_props *const props)
{
    int result = 0;
    if (strcmp(key, "Name") == 0) {
        result = read_string_variant(message, props->name, sizeof(props->name));
        props->has_name = result >= 0;
    } else if (strcmp(key, "Address") == 0) {
        result = read_string_variant(message, props->address, sizeof(props->address));
        props->has_address = result >= 0;
    } else if (strcmp(key, "UUID") == 0) {
        result = read_string_variant(message, props->uuid, sizeof(props->uuid));
        props->has_uuid = result >= 0;
    } else {
        return 0;
    }
    return result < 0 ? result : 1;
}

/**
 * Reads one property whose variant has the expected type, or skips it.
 *
 * @param message The message, positioned at the variant.
 * @param key     The property name.
 * @param props   Receives the value.
 * @return 0, or a negative errno.
 */
static int read_property(sd_bus_message *const message, const char *const key,
                         acaia_bluez_props *const props)
{
    const char *contents = NULL;
    const int peeked = sd_bus_message_peek_type(message, NULL, &contents);
    if (peeked < 0) {
        return peeked;
    }
    const char *const type = contents != NULL ? contents : "";
    if (strcmp(type, "s") == 0) {
        const int result = read_string_property(message, key, props);
        if (result != 0) {
            return result < 0 ? result : 0;
        }
    } else if (strcmp(type, "n") == 0 && strcmp(key, "RSSI") == 0) {
        props->has_rssi = true;
        return read_basic_variant(message, "n", &props->rssi);
    } else if (strcmp(type, "b") == 0 && strcmp(key, "Powered") == 0) {
        return read_bool_variant(message, &props->has_powered, &props->powered);
    } else if (strcmp(type, "b") == 0 && strcmp(key, "Connected") == 0) {
        return read_bool_variant(message, &props->has_connected, &props->connected);
    } else if (strcmp(type, "b") == 0 && strcmp(key, "ServicesResolved") == 0) {
        return read_bool_variant(message, &props->has_resolved, &props->resolved);
    } else if (strcmp(type, "ay") == 0 && strcmp(key, "Value") == 0) {
        return read_bytes_variant(message, props);
    }
    return sd_bus_message_skip(message, "v");
}

int acaia_bluez_read_props(sd_bus_message *const message, acaia_bluez_props *const props)
{
    memset(props, 0, sizeof(*props));
    int result = sd_bus_message_enter_container(message, 'a', "{sv}");
    if (result < 0) {
        return result;
    }
    while ((result = sd_bus_message_enter_container(message, 'e', "sv")) > 0) {
        const char *key = NULL;
        result = sd_bus_message_read(message, "s", &key);
        if (result >= 0) {
            result = read_property(message, key, props);
        }
        if (result >= 0) {
            result = sd_bus_message_exit_container(message);
        }
        if (result < 0) {
            return result;
        }
    }
    if (result < 0) {
        return result;
    }
    return sd_bus_message_exit_container(message);
}

int acaia_bluez_read_interfaces(sd_bus_message *const message, const char *const path,
                                const acaia_bluez_object_fn fn, void *const context)
{
    int result = sd_bus_message_enter_container(message, 'a', "{sa{sv}}");
    if (result < 0) {
        return result;
    }
    while ((result = sd_bus_message_enter_container(message, 'e', "sa{sv}")) > 0) {
        const char *iface = NULL;
        acaia_bluez_props props;
        result = sd_bus_message_read(message, "s", &iface);
        if (result >= 0) {
            result = acaia_bluez_read_props(message, &props);
        }
        if (result >= 0) {
            fn(context, path, iface, &props);
            result = sd_bus_message_exit_container(message);
        }
        if (result < 0) {
            return result;
        }
    }
    if (result < 0) {
        return result;
    }
    return sd_bus_message_exit_container(message);
}

/**
 * Reads the reply of GetManagedObjects: a{oa{sa{sv}}}.
 *
 * @param reply   The reply.
 * @param fn      Called for each interface of each object.
 * @param context Passed to `fn`.
 * @return 0, or a negative errno.
 */
static int read_managed_objects(sd_bus_message *const reply, const acaia_bluez_object_fn fn,
                                void *const context)
{
    int result = sd_bus_message_enter_container(reply, 'a', "{oa{sa{sv}}}");
    if (result < 0) {
        return result;
    }
    while ((result = sd_bus_message_enter_container(reply, 'e', "oa{sa{sv}}")) > 0) {
        const char *path = NULL;
        result = sd_bus_message_read(reply, "o", &path);
        if (result >= 0) {
            result = acaia_bluez_read_interfaces(reply, path, fn, context);
        }
        if (result >= 0) {
            result = sd_bus_message_exit_container(reply);
        }
        if (result < 0) {
            return result;
        }
    }
    if (result < 0) {
        return result;
    }
    return sd_bus_message_exit_container(reply);
}

acaia_linux_error acaia_bluez_for_each_object(acaia_linux *const handle,
                                              const uint64_t timeout_us,
                                              const acaia_bluez_object_fn fn, void *const context,
                                              const acaia_linux_error fallback)
{
    sd_bus_message *call = NULL;
    sd_bus_message *reply = NULL;
    const int prepared = acaia_bluez_new_call(handle, "/", DBUS_OBJECT_MANAGER,
                                              "GetManagedObjects", &call);
    const acaia_linux_error error =
        acaia_bluez_send(handle, call, prepared, timeout_us, &reply, fallback);
    if (error != ACAIA_LINUX_OK) {
        return error;
    }
    const int result = read_managed_objects(reply, fn, context);
    sd_bus_message_unref(reply);
    return result < 0 ? acaia_bluez_error(result, NULL, fallback) : ACAIA_LINUX_OK;
}

acaia_linux_error acaia_bluez_get_all(acaia_linux *const handle, const char *const path,
                                      const char *const iface, const uint64_t timeout_us,
                                      acaia_bluez_props *const props,
                                      const acaia_linux_error fallback)
{
    sd_bus_message *call = NULL;
    sd_bus_message *reply = NULL;
    int prepared = acaia_bluez_new_call(handle, path, DBUS_PROPERTIES, "GetAll", &call);
    if (prepared >= 0) {
        prepared = sd_bus_message_append(call, "s", iface);
    }
    const acaia_linux_error error =
        acaia_bluez_send(handle, call, prepared, timeout_us, &reply, fallback);
    if (error != ACAIA_LINUX_OK) {
        return error;
    }
    const int result = acaia_bluez_read_props(reply, props);
    props->has_value = false; /* The bytes would not outlive the reply. */
    props->value = NULL;
    sd_bus_message_unref(reply);
    return result < 0 ? acaia_bluez_error(result, NULL, fallback) : ACAIA_LINUX_OK;
}

acaia_linux_error acaia_bluez_check_powered(acaia_linux *const handle, const uint64_t timeout_us)
{
    acaia_bluez_props props;
    const acaia_linux_error error =
        acaia_bluez_get_all(handle, handle->adapter_path, BLUEZ_ADAPTER, timeout_us, &props,
                            ACAIA_LINUX_BLUETOOTH_UNSUPPORTED);
    if (error != ACAIA_LINUX_OK) {
        return error;
    }
    return (props.has_powered && !props.powered) ? ACAIA_LINUX_BLUETOOTH_POWERED_OFF
                                                 : ACAIA_LINUX_OK;
}

acaia_linux_error acaia_bluez_call(acaia_linux *const handle, const char *const path,
                                   const char *const iface, const char *const member,
                                   const uint64_t timeout_us, const acaia_linux_error fallback)
{
    sd_bus_message *call = NULL;
    const int prepared = acaia_bluez_new_call(handle, path, iface, member, &call);
    return acaia_bluez_send(handle, call, prepared, timeout_us, NULL, fallback);
}

/**
 * Remembers the first adapter object.
 *
 * @param context The handle.
 * @param path    The object path.
 * @param iface   The interface.
 * @param props   Its properties (unused).
 */
static void find_adapter(void *const context, const char *const path, const char *const iface,
                         const acaia_bluez_props *const props)
{
    acaia_linux *const handle = (acaia_linux *)context;
    (void)props;
    if (handle->adapter_path[0] == '\0' && strcmp(iface, BLUEZ_ADAPTER) == 0) {
        acaia_bluez_copy_string(handle->adapter_path, sizeof(handle->adapter_path), path);
    }
}

acaia_linux_error acaia_linux_open(const acaia_linux_callbacks *const callbacks,
                                   acaia_linux **const handle)
{
    if (callbacks == NULL || handle == NULL) {
        return ACAIA_LINUX_INVALID_ARGUMENT;
    }
    *handle = NULL;
    acaia_linux *const created = (acaia_linux *)calloc(1u, sizeof(*created));
    if (created == NULL) {
        return ACAIA_LINUX_SYSTEM_ERROR;
    }
    created->callbacks = *callbacks;
    const int result = sd_bus_open_system(&created->bus);
    acaia_linux_error error =
        result < 0 ? acaia_bluez_error(result, NULL, ACAIA_LINUX_BLUETOOTH_UNSUPPORTED)
                   : ACAIA_LINUX_OK;
    if (error == ACAIA_LINUX_OK) {
        error = acaia_bluez_for_each_object(created, BUS_DEFAULT_TIMEOUT_US, find_adapter, created,
                                            ACAIA_LINUX_BLUETOOTH_UNSUPPORTED);
    }
    if (error == ACAIA_LINUX_OK && created->adapter_path[0] == '\0') {
        error = ACAIA_LINUX_BLUETOOTH_UNSUPPORTED;
    }
    if (error != ACAIA_LINUX_OK) {
        sd_bus_flush_close_unref(created->bus);
        free(created);
        return error;
    }
    *handle = created;
    return ACAIA_LINUX_OK;
}

acaia_linux_error acaia_linux_close(acaia_linux *const handle)
{
    if (handle == NULL) {
        return ACAIA_LINUX_OK;
    }
    if (acaia_bluez_in_callback(handle)) {
        return ACAIA_LINUX_BUSY;
    }
    /* Closing releases the handle in every case. The connection and the scan end with the bus,
     * so the first error is reported but does not stop the rest. */
    acaia_linux_error error = ACAIA_LINUX_OK;
    if (handle->connected) {
        error = acaia_linux_disconnect(handle);
    }
    if (handle->scan.running) {
        const acaia_linux_error stopped = acaia_linux_scan_stop(handle);
        error = error != ACAIA_LINUX_OK ? error : stopped;
    }
    acaia_bluez_connection_reset(handle);
    sd_bus_flush_close_unref(handle->bus);
    free(handle);
    return error;
}
