/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file linux_internal.h
 * Declarations shared by the sources of the Linux transport. Not installed.
 */

#ifndef ACAIA_LINUX_INTERNAL_H
#define ACAIA_LINUX_INTERNAL_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include <systemd/sd-bus.h>

#include "../visibility.h"
#include "scan_list.h"
#include "scan_window.h"

#include "acaia/linux.h"

/** The well-known bus name of BlueZ. */
#define BLUEZ_SERVICE "org.bluez"

/** The adapter interface. */
#define BLUEZ_ADAPTER "org.bluez.Adapter1"

/** The device interface. */
#define BLUEZ_DEVICE "org.bluez.Device1"

/** The GATT service interface. */
#define BLUEZ_GATT_SERVICE "org.bluez.GattService1"

/** The GATT characteristic interface. */
#define BLUEZ_GATT_CHARACTERISTIC "org.bluez.GattCharacteristic1"

/** The standard properties interface. */
#define DBUS_PROPERTIES "org.freedesktop.DBus.Properties"

/** The standard object manager interface. */
#define DBUS_OBJECT_MANAGER "org.freedesktop.DBus.ObjectManager"

/** The size of the D-Bus object paths the transport keeps. */
#define OBJECT_PATH_SIZE 192

/** The size of a UUID string with its NUL. */
#define UUID_SIZE 37

/** The timeout of a call that sd-bus chooses: 0 asks for its default of 25 seconds. */
#define BUS_DEFAULT_TIMEOUT_US 0u

/** The timeout of the calls that clean up after a failure, and of reading a device in a scan. */
#define BUS_SHORT_TIMEOUT_US 2000000u

/** The properties of one BlueZ interface that the transport reads. */
typedef struct acaia_bluez_props {
    bool has_name;                          /**< Whether `name` is set. */
    char name[ACAIA_LINUX_NAME_SIZE];       /**< Device1.Name. */
    bool has_address;                       /**< Whether `address` is set. */
    char address[ACAIA_LINUX_ADDRESS_SIZE]; /**< Device1.Address. */
    bool has_rssi;                          /**< Whether `rssi` is set. */
    int16_t rssi;                           /**< Device1.RSSI. */
    bool has_uuid;                          /**< Whether `uuid` is set. */
    char uuid[UUID_SIZE];                   /**< GattService1/GattCharacteristic1.UUID. */
    bool has_powered;                       /**< Whether `powered` is set. */
    bool powered;                           /**< Adapter1.Powered. */
    bool has_connected;                     /**< Whether `connected` is set. */
    bool connected;                         /**< Device1.Connected. */
    bool has_resolved;                      /**< Whether `resolved` is set. */
    bool resolved;                          /**< Device1.ServicesResolved. */
    bool has_value;                         /**< Whether `value` is set. */
    const uint8_t *value;                   /**< GattCharacteristic1.Value, in the message. */
    size_t value_length;                    /**< The number of bytes of `value`. */
} acaia_bluez_props;

/** The state of a transport handle. */
struct acaia_linux {
    sd_bus *bus;                             /**< The system bus. */
    acaia_linux_callbacks callbacks;         /**< The application's callbacks. */
    unsigned callback_depth;                 /**< The number of callbacks running. */
    char adapter_path[OBJECT_PATH_SIZE];     /**< The adapter, such as /org/bluez/hci0. */
    acaia_scan_window scan;                  /**< The state of the scan. */
    acaia_scan_list scan_list;               /**< The list of the last scan window. */
    bool connected;                          /**< Whether notifications are on and writes go. */
    bool link_up;                            /**< Device1.Connected as last seen. */
    bool resolved;                           /**< Device1.ServicesResolved as last seen. */
    char device_path[OBJECT_PATH_SIZE];      /**< The connected device. */
    char notify_path[OBJECT_PATH_SIZE];      /**< The notify characteristic. */
    char write_path[OBJECT_PATH_SIZE];       /**< The write characteristic. */
    sd_bus_slot *device_slot;                /**< PropertiesChanged of the device. */
    sd_bus_slot *notify_slot;                /**< PropertiesChanged of the notify characteristic. */
};

/**
 * Receives one interface of one object.
 *
 * @param context The context of the iteration.
 * @param path    The object path.
 * @param iface   The interface name.
 * @param props   Its properties.
 */
typedef void (*acaia_bluez_object_fn)(void *context, const char *path, const char *iface,
                                      const acaia_bluez_props *props);

/**
 * Converts a failed sd-bus call to a transport error.
 *
 * @param result   The negative errno the call returned.
 * @param error    The D-Bus error, which may be NULL or unset.
 * @param fallback The error for failures that have no more specific meaning.
 * @return The error.
 */
ACAIA_INTERNAL
acaia_linux_error acaia_bluez_error(int result, const sd_bus_error *error,
                                    acaia_linux_error fallback);

/**
 * Reads an a{sv} property dictionary at the read position of a message.
 *
 * @param message The message.
 * @param props   Receives the properties it knows. Cleared first.
 * @return 0, or a negative errno.
 */
ACAIA_INTERNAL
int acaia_bluez_read_props(sd_bus_message *message, acaia_bluez_props *props);

/**
 * Reads an a{sa{sv}} interface dictionary and calls `fn` for each interface.
 *
 * @param message The message.
 * @param path    The object path the dictionary belongs to.
 * @param fn      The function.
 * @param context Passed to `fn`.
 * @return 0, or a negative errno.
 */
ACAIA_INTERNAL
int acaia_bluez_read_interfaces(sd_bus_message *message, const char *path,
                                acaia_bluez_object_fn fn, void *context);

/**
 * Creates a method call to a BlueZ object.
 *
 * @param handle The handle.
 * @param path   The object path.
 * @param iface  The interface.
 * @param member The method.
 * @param call   Receives the message.
 * @return 0, or a negative errno.
 */
ACAIA_INTERNAL
int acaia_bluez_new_call(acaia_linux *handle, const char *path, const char *iface,
                         const char *member, sd_bus_message **call);

/**
 * Sends a method call and waits for the reply. Releases the call in every case.
 *
 * @param handle     The handle.
 * @param call       The call, from `acaia_bluez_new_call`. May be NULL when `prepared` < 0.
 * @param prepared   The result of preparing the call: a negative errno skips sending.
 * @param timeout_us The timeout, or `BUS_DEFAULT_TIMEOUT_US`.
 * @param reply      Receives the reply on success, to release with `sd_bus_message_unref`; or
 *                   NULL when the reply is not needed.
 * @param fallback   The error for failures that have no more specific meaning.
 * @return `ACAIA_LINUX_OK`, or an error.
 */
ACAIA_INTERNAL
acaia_linux_error acaia_bluez_send(acaia_linux *handle, sd_bus_message *call, int prepared,
                                   uint64_t timeout_us, sd_bus_message **reply,
                                   acaia_linux_error fallback);

/**
 * Calls ObjectManager.GetManagedObjects of BlueZ and calls `fn` for each interface of each
 * object.
 *
 * @param handle     The handle.
 * @param timeout_us The timeout of the call.
 * @param fn         The function.
 * @param context    Passed to `fn`.
 * @param fallback   The error for failures that have no more specific meaning.
 * @return `ACAIA_LINUX_OK`, or an error.
 */
ACAIA_INTERNAL
acaia_linux_error acaia_bluez_for_each_object(acaia_linux *handle, uint64_t timeout_us,
                                              acaia_bluez_object_fn fn, void *context,
                                              acaia_linux_error fallback);

/**
 * Reads all properties of one interface of an object. The byte value is not kept.
 *
 * @param handle     The handle.
 * @param path       The object path.
 * @param iface      The interface.
 * @param timeout_us The timeout of the call.
 * @param props      Receives the properties.
 * @param fallback   The error for failures that have no more specific meaning.
 * @return `ACAIA_LINUX_OK`, or an error.
 */
ACAIA_INTERNAL
acaia_linux_error acaia_bluez_get_all(acaia_linux *handle, const char *path, const char *iface,
                                      uint64_t timeout_us, acaia_bluez_props *props,
                                      acaia_linux_error fallback);

/**
 * Checks that the adapter is powered.
 *
 * @param handle     The handle.
 * @param timeout_us The timeout of the call.
 * @return `ACAIA_LINUX_OK`, `ACAIA_LINUX_BLUETOOTH_POWERED_OFF`, or another error.
 */
ACAIA_INTERNAL
acaia_linux_error acaia_bluez_check_powered(acaia_linux *handle, uint64_t timeout_us);

/**
 * Calls a method without arguments on a BlueZ object.
 *
 * @param handle     The handle.
 * @param path       The object path.
 * @param iface      The interface.
 * @param member     The method.
 * @param timeout_us The timeout of the call.
 * @param fallback   The error for failures that have no more specific meaning.
 * @return `ACAIA_LINUX_OK`, or an error.
 */
ACAIA_INTERNAL
acaia_linux_error acaia_bluez_call(acaia_linux *handle, const char *path, const char *iface,
                                   const char *member, uint64_t timeout_us,
                                   acaia_linux_error fallback);

/**
 * Copies a string into a buffer, truncating it to fit.
 *
 * @param destination The buffer.
 * @param size        Its size.
 * @param source      The string.
 */
ACAIA_INTERNAL
void acaia_bluez_copy_string(char *destination, size_t size, const char *source);

/**
 * Whether `path` is `parent` or lies below it.
 *
 * @param path   An object path.
 * @param parent Another object path.
 * @return true when `path` begins with `parent` followed by '/' or the end.
 */
ACAIA_INTERNAL
bool acaia_bluez_path_is_below(const char *path, const char *parent);

/**
 * Clears the connection state after the link has ended, and releases its signal matches.
 *
 * @param handle The handle.
 */
ACAIA_INTERNAL
void acaia_bluez_connection_reset(acaia_linux *handle);

/**
 * Marks the start of a callback into the application. Every callback runs between this and
 * `acaia_bluez_leave_callback`, so that the functions a callback must not call can refuse.
 *
 * @param handle The handle.
 */
ACAIA_INTERNAL
void acaia_bluez_enter_callback(acaia_linux *handle);

/**
 * Marks the end of a callback into the application.
 *
 * @param handle The handle.
 */
ACAIA_INTERNAL
void acaia_bluez_leave_callback(acaia_linux *handle);

/**
 * Whether a callback into the application is running.
 *
 * @param handle The handle.
 * @return true inside a callback.
 */
ACAIA_INTERNAL
bool acaia_bluez_in_callback(const acaia_linux *handle);

/**
 * Ends the window of a running scan when it is due: reads the scales BlueZ heard, stops
 * discovery, starts the next window of a continuous scan, and calls `scan_result` with the list
 * or the error. Does nothing otherwise.
 *
 * @param handle The handle, outside a callback.
 */
ACAIA_INTERNAL
void acaia_bluez_scan_poll(acaia_linux *handle);

#endif /* ACAIA_LINUX_INTERNAL_H */
