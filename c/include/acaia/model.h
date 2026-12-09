/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file model.h
 * Scale models, identified by the advertised Bluetooth name, and the GATT services of the
 * protocol. See sections 2 and 7 of the Acaia Open Protocol.
 */

#ifndef ACAIA_MODEL_H
#define ACAIA_MODEL_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/** A scale model. The numeric values are stable across versions. */
typedef enum acaia_model {
    /** The name does not identify a supported scale. */
    ACAIA_MODEL_NONE = 0,

    /** Cinco. */
    ACAIA_MODEL_CINCO = 1,

    /** Cosmo. */
    ACAIA_MODEL_COSMO = 2,

    /** Lunar. */
    ACAIA_MODEL_LUNAR = 3,

    /** Onyx. */
    ACAIA_MODEL_ONYX = 4,

    /** A scale of the same family as Umbra whose name (prefix `ACAIAS`) does not give its model. */
    ACAIA_MODEL_OTHER = 5,

    /** Pearl. */
    ACAIA_MODEL_PEARL = 6,

    /** A Pearl or a Lunar: the prefixes `INFOS` and `PROCHBT` do not say which. */
    ACAIA_MODEL_PEARL_OR_LUNAR = 7,

    /** Pearl S. */
    ACAIA_MODEL_PEARL_S = 8,

    /** Pyxis. */
    ACAIA_MODEL_PYXIS = 9,

    /** Pyxis2. */
    ACAIA_MODEL_PYXIS_2 = 10,

    /** Umbra and Umbra Duo. */
    ACAIA_MODEL_UMBRA = 11
} acaia_model;

/**
 * Identifies a model from an advertised Bluetooth name.
 *
 * The name must begin with one of the model's prefixes. The case of the ASCII letters A to Z is
 * ignored, every other byte is compared exactly, and the name is not trimmed. When more than one
 * prefix matches, the longest one wins. See section 2.1 of the Acaia Open Protocol.
 *
 * @param name   The local name bytes from the advertisement, in UTF-8. Need not end with a NUL.
 *               May be NULL when `length` is 0.
 * @param length The number of bytes in `name`.
 * @return The model, or `ACAIA_MODEL_NONE` when the name does not identify a supported scale.
 */
acaia_model acaia_model_from_name(const char *name, size_t length);

/**
 * Whether a scale gets the heartbeat command: its name begins with `PROCHBT`.
 *
 * The name decides, not the model. See section 5.1 of the Acaia Open Protocol. Pass the result
 * to `acaia_session_init`.
 *
 * @param name   The local name bytes from the advertisement. May be NULL when `length` is 0.
 * @param length The number of bytes in `name`.
 * @return true when the name identifies a supported scale through the prefix `PROCHBT`.
 */
bool acaia_name_needs_heartbeat(const char *name, size_t length);

/**
 * A short English name for a model, for display.
 *
 * @param model A model.
 * @return For example "Pearl S" or "Pearl or Lunar". "Unknown" for `ACAIA_MODEL_NONE` and for
 *         values outside the enumeration. Never NULL.
 */
const char *acaia_model_name(acaia_model model);

/**
 * Whether a model has a timer. Umbra and Umbra Duo have none, and a scale whose name does not
 * give its model (`ACAIA_MODEL_OTHER`) is treated as Umbra. The session refuses timer commands
 * for them.
 *
 * @param model A model.
 * @return false for `ACAIA_MODEL_UMBRA`, for `ACAIA_MODEL_OTHER`, and for values that are not a
 *         supported model.
 */
bool acaia_model_has_timer(acaia_model model);

/** The length of a UUID in bytes. */
#define ACAIA_UUID_LENGTH 16

/** The number of GATT services of the protocol. */
#define ACAIA_GATT_SERVICE_COUNT 3

/**
 * One GATT service of the protocol, with its two characteristics. See section 2.2 of the Acaia
 * Open Protocol.
 *
 * The strings are the full 128-bit form in lowercase, as BlueZ reports them, for example
 * `"00001820-0000-1000-8000-00805f9b34fb"` for the 16-bit UUID `1820`.
 *
 * The byte arrays are in the order the UUID is written (big-endian). NimBLE's `BLE_UUID128_INIT`
 * and Zephyr's `BT_UUID_INIT_128` take the bytes in little-endian order: reverse them first.
 */
typedef struct acaia_gatt_service {
    /** The service UUID as a string. */
    const char *service;

    /** The notify characteristic (scale to application) as a string. */
    const char *notify;

    /** The write characteristic (application to scale) as a string. */
    const char *write;

    /** The 16-bit form of the service UUID, or 0 when it has none. */
    uint16_t service16;

    /** The 16-bit form of the notify characteristic UUID, or 0 when it has none. */
    uint16_t notify16;

    /** The 16-bit form of the write characteristic UUID, or 0 when it has none. */
    uint16_t write16;

    /** The service UUID in written order. */
    uint8_t service_bytes[ACAIA_UUID_LENGTH];

    /** The notify characteristic UUID in written order. */
    uint8_t notify_bytes[ACAIA_UUID_LENGTH];

    /** The write characteristic UUID in written order. */
    uint8_t write_bytes[ACAIA_UUID_LENGTH];
} acaia_gatt_service;

/**
 * The GATT services of the protocol, in the order to prefer them.
 *
 * A scale offers one of them. After connecting, discover the services of the scale and use the
 * first entry it offers. Do not choose the service from the name of the scale. A service whose
 * notify and write characteristics are the same (`1820`) uses one characteristic for both.
 *
 * @param index 0 to `ACAIA_GATT_SERVICE_COUNT - 1`.
 * @return The service, or NULL when `index` is out of range.
 */
const acaia_gatt_service *acaia_gatt_service_at(size_t index);

/**
 * Finds the service of the protocol that a UUID string names.
 *
 * @param uuid A UUID in the full 128-bit form, in any letter case, NUL-terminated. The 16-bit
 *             form (`"1820"`) is accepted too.
 * @return The service, or NULL when `uuid` is NULL or names no service of the protocol.
 */
const acaia_gatt_service *acaia_gatt_service_find(const char *uuid);

#ifdef __cplusplus
}
#endif

#endif /* ACAIA_MODEL_H */
