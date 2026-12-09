/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file model.c
 * Scale models and the GATT services of the protocol. See sections 2 and 7 of the Acaia Open
 * Protocol.
 */

#include "acaia/model.h"

#include <string.h>

#include "internal.h"

/** The offset of the unit byte in the status message of most models. */
#define STANDARD_UNIT_INDEX 2u

/** The offset of the unit byte in the status message of Cosmo, Pyxis2, and Umbra. */
#define UMBRA_FAMILY_UNIT_INDEX 4u

/** The number of hexadecimal digits in a 16-bit UUID. */
#define UUID16_DIGITS 4u

/** One name prefix and the model it identifies. */
typedef struct name_prefix {
    /** The prefix in uppercase. */
    const char *prefix;

    /** The model. */
    acaia_model model;
} name_prefix;

/** The prefixes of section 7. Where one prefix begins another, the longest match wins. */
static const name_prefix prefixes[] = {
    { "ACAIAL", ACAIA_MODEL_LUNAR },   { "ACAIAM-O", ACAIA_MODEL_ONYX },
    { "ACAIAP", ACAIA_MODEL_PEARL },   { "ACAIAS", ACAIA_MODEL_OTHER },
    { "ACAIAS-P", ACAIA_MODEL_PYXIS_2 }, { "CINCO", ACAIA_MODEL_CINCO },
    { "COSMO", ACAIA_MODEL_COSMO },    { "INFOS", ACAIA_MODEL_PEARL_OR_LUNAR },
    { "LUNAR-", ACAIA_MODEL_LUNAR },   { "PEARL", ACAIA_MODEL_PEARL },
    { "PEARLS", ACAIA_MODEL_PEARL_S }, { "PROCHBT", ACAIA_MODEL_PEARL_OR_LUNAR },
    { "PYXIS", ACAIA_MODEL_PYXIS },    { "UMBRA", ACAIA_MODEL_UMBRA },
};

/** The prefix of the names whose scales get the heartbeat command. */
static const char heartbeat_prefix[] = "PROCHBT";

/** The GATT services of section 2.2, in the order to prefer them. */
static const acaia_gatt_service services[ACAIA_GATT_SERVICE_COUNT] = {
    { "00001820-0000-1000-8000-00805f9b34fb", "00002a80-0000-1000-8000-00805f9b34fb",
      "00002a80-0000-1000-8000-00805f9b34fb", 0x1820u, 0x2A80u, 0x2A80u,
      { 0x00, 0x00, 0x18, 0x20, 0x00, 0x00, 0x10, 0x00, 0x80, 0x00, 0x00, 0x80, 0x5F, 0x9B, 0x34, 0xFB },
      { 0x00, 0x00, 0x2A, 0x80, 0x00, 0x00, 0x10, 0x00, 0x80, 0x00, 0x00, 0x80, 0x5F, 0x9B, 0x34, 0xFB },
      { 0x00, 0x00, 0x2A, 0x80, 0x00, 0x00, 0x10, 0x00, 0x80, 0x00, 0x00, 0x80, 0x5F, 0x9B, 0x34, 0xFB } },
    { "49535343-fe7d-4ae5-8fa9-9fafd205e455", "49535343-1e4d-4bd9-ba61-23c647249616",
      "49535343-8841-43f4-a8d4-ecbe34729bb3", 0u, 0u, 0u,
      { 0x49, 0x53, 0x53, 0x43, 0xFE, 0x7D, 0x4A, 0xE5, 0x8F, 0xA9, 0x9F, 0xAF, 0xD2, 0x05, 0xE4, 0x55 },
      { 0x49, 0x53, 0x53, 0x43, 0x1E, 0x4D, 0x4B, 0xD9, 0xBA, 0x61, 0x23, 0xC6, 0x47, 0x24, 0x96, 0x16 },
      { 0x49, 0x53, 0x53, 0x43, 0x88, 0x41, 0x43, 0xF4, 0xA8, 0xD4, 0xEC, 0xBE, 0x34, 0x72, 0x9B, 0xB3 } },
    { "0000fe40-cc7a-482a-984a-7f2ed5b3e58f", "0000fe42-8e22-4541-9d4c-21edae82ed19",
      "0000fe41-8e22-4541-9d4c-21edae82ed19", 0u, 0u, 0u,
      { 0x00, 0x00, 0xFE, 0x40, 0xCC, 0x7A, 0x48, 0x2A, 0x98, 0x4A, 0x7F, 0x2E, 0xD5, 0xB3, 0xE5, 0x8F },
      { 0x00, 0x00, 0xFE, 0x42, 0x8E, 0x22, 0x45, 0x41, 0x9D, 0x4C, 0x21, 0xED, 0xAE, 0x82, 0xED, 0x19 },
      { 0x00, 0x00, 0xFE, 0x41, 0x8E, 0x22, 0x45, 0x41, 0x9D, 0x4C, 0x21, 0xED, 0xAE, 0x82, 0xED, 0x19 } },
};

/**
 * Converts an ASCII lowercase letter to uppercase and returns every other byte unchanged.
 * Comparing bytes keeps the match independent of locale.
 *
 * @param byte A byte of the name.
 * @return The byte, with a to z changed to A to Z.
 */
static unsigned char ascii_upper(const unsigned char byte)
{
    return (byte >= 'a' && byte <= 'z') ? (unsigned char)(byte - ('a' - 'A')) : byte;
}

/**
 * Whether a name begins with a prefix, ignoring the case of ASCII letters.
 *
 * @param name   The name bytes.
 * @param length The number of bytes.
 * @param prefix The prefix in uppercase, NUL-terminated.
 * @return true when the name begins with the prefix.
 */
static bool has_prefix(const char *const name, const size_t length, const char *const prefix)
{
    const size_t prefix_length = strlen(prefix);
    if (length < prefix_length) {
        return false;
    }
    for (size_t index = 0; index < prefix_length; index++) {
        if (ascii_upper((unsigned char)name[index]) != (unsigned char)prefix[index]) {
            return false;
        }
    }
    return true;
}

/**
 * Finds the longest prefix that begins a name.
 *
 * @param name   The name bytes. May be NULL when `length` is 0.
 * @param length The number of bytes.
 * @return The entry, or NULL when no prefix matches.
 */
static const name_prefix *longest_match(const char *const name, const size_t length)
{
    const name_prefix *best = NULL;
    if (name == NULL) {
        return NULL;
    }
    for (size_t index = 0; index < sizeof(prefixes) / sizeof(prefixes[0]); index++) {
        const name_prefix *const entry = &prefixes[index];
        if (has_prefix(name, length, entry->prefix) &&
            (best == NULL || strlen(entry->prefix) > strlen(best->prefix))) {
            best = entry;
        }
    }
    return best;
}

acaia_model acaia_model_from_name(const char *const name, const size_t length)
{
    const name_prefix *const match = longest_match(name, length);
    return match == NULL ? ACAIA_MODEL_NONE : match->model;
}

bool acaia_name_needs_heartbeat(const char *const name, const size_t length)
{
    const name_prefix *const match = longest_match(name, length);
    return match != NULL && strcmp(match->prefix, heartbeat_prefix) == 0;
}

const char *acaia_model_name(const acaia_model model)
{
    switch (model) {
    case ACAIA_MODEL_CINCO:
        return "Cinco";
    case ACAIA_MODEL_COSMO:
        return "Cosmo";
    case ACAIA_MODEL_LUNAR:
        return "Lunar";
    case ACAIA_MODEL_ONYX:
        return "Onyx";
    case ACAIA_MODEL_OTHER:
        return "Acaia scale";
    case ACAIA_MODEL_PEARL:
        return "Pearl";
    case ACAIA_MODEL_PEARL_OR_LUNAR:
        return "Pearl or Lunar";
    case ACAIA_MODEL_PEARL_S:
        return "Pearl S";
    case ACAIA_MODEL_PYXIS:
        return "Pyxis";
    case ACAIA_MODEL_PYXIS_2:
        return "Pyxis2";
    case ACAIA_MODEL_UMBRA:
        return "Umbra";
    case ACAIA_MODEL_NONE:
    default:
        return "Unknown";
    }
}

bool acaia_model_is_supported(const acaia_model model)
{
    return model >= ACAIA_MODEL_CINCO && model <= ACAIA_MODEL_UMBRA;
}

bool acaia_model_has_timer(const acaia_model model)
{
    return acaia_model_is_supported(model) && model != ACAIA_MODEL_UMBRA && model != ACAIA_MODEL_OTHER;
}

uint8_t acaia_model_timer_length(const acaia_model model)
{
    return model == ACAIA_MODEL_ONYX ? ACAIA_TIMER_ITEM_LONG : ACAIA_TIMER_ITEM_SHORT;
}

uint8_t acaia_model_status_unit_index(const acaia_model model)
{
    switch (model) {
    case ACAIA_MODEL_ONYX:
        return ACAIA_NO_UNIT_INDEX;
    case ACAIA_MODEL_COSMO:
    case ACAIA_MODEL_OTHER:
    case ACAIA_MODEL_PYXIS_2:
    case ACAIA_MODEL_UMBRA:
        return UMBRA_FAMILY_UNIT_INDEX;
    default:
        return STANDARD_UNIT_INDEX;
    }
}

bool acaia_model_decimals_from_status(const acaia_model model)
{
    return model == ACAIA_MODEL_CINCO || model == ACAIA_MODEL_PYXIS;
}

bool acaia_model_sends_timer_messages(const acaia_model model)
{
    return model == ACAIA_MODEL_PYXIS_2;
}

const acaia_gatt_service *acaia_gatt_service_at(const size_t index)
{
    return index < ACAIA_GATT_SERVICE_COUNT ? &services[index] : NULL;
}

/**
 * Compares two NUL-terminated strings, ignoring the case of ASCII letters.
 *
 * @param a A string.
 * @param b Another string.
 * @return true when they are equal apart from letter case.
 */
static bool equal_ignoring_case(const char *a, const char *b)
{
    while (*a != '\0' && *b != '\0') {
        if (ascii_upper((unsigned char)*a) != ascii_upper((unsigned char)*b)) {
            return false;
        }
        a++;
        b++;
    }
    return *a == *b;
}

/**
 * Whether a string is the 16-bit form of a UUID: exactly four hexadecimal digits.
 *
 * @param uuid  The string.
 * @param value Receives the value.
 * @return true when the string has that form.
 */
static bool parse_uuid16(const char *const uuid, uint16_t *const value)
{
    uint16_t result = 0;
    size_t index = 0;
    for (; uuid[index] != '\0'; index++) {
        const unsigned char digit = ascii_upper((unsigned char)uuid[index]);
        unsigned nibble = 0;
        if (index >= UUID16_DIGITS) {
            return false;
        } else if (digit >= '0' && digit <= '9') {
            nibble = (unsigned)(digit - '0');
        } else if (digit >= 'A' && digit <= 'F') {
            nibble = (unsigned)(digit - 'A' + 10);
        } else {
            return false;
        }
        result = (uint16_t)(((unsigned)result << 4u) | nibble);
    }
    *value = result;
    return index == UUID16_DIGITS;
}

const acaia_gatt_service *acaia_gatt_service_find(const char *const uuid)
{
    if (uuid == NULL) {
        return NULL;
    }
    uint16_t short_form = 0;
    const bool is_short = parse_uuid16(uuid, &short_form);
    for (size_t index = 0; index < ACAIA_GATT_SERVICE_COUNT; index++) {
        const acaia_gatt_service *const service = &services[index];
        if (equal_ignoring_case(uuid, service->service) ||
            (is_short && service->service16 != 0u && service->service16 == short_form)) {
            return service;
        }
    }
    return NULL;
}
