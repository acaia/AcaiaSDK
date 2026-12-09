/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file messages.c
 * Decodes event messages and status messages. See section 6 of the Acaia Open Protocol.
 */

#include "acaia/protocol.h"

#include <string.h>

#include "internal.h"

/** The id of the weight item. */
#define ITEM_WEIGHT 0x05u

/** The id of the battery item. */
#define ITEM_BATTERY 0x06u

/** The id of the timer item. */
#define ITEM_TIMER 0x07u

/** The id of the key item, passed over by its length. */
#define ITEM_KEY 0x08u

/** The id of the acknowledgement item, passed over by its length. */
#define ITEM_ACKNOWLEDGEMENT 0x0Bu

/** The data length of the weight item. */
#define WEIGHT_LENGTH 6u

/** The data length of the battery item. */
#define BATTERY_LENGTH 1u

/** The data length of the key item. */
#define KEY_LENGTH 1u

/** The data length of the acknowledgement item. */
#define ACKNOWLEDGEMENT_LENGTH 2u

/** The index of the decimal places byte in the weight data. */
#define WEIGHT_DECIMALS_INDEX 4u

/** The index of the flags byte in the weight data. */
#define WEIGHT_FLAGS_INDEX 5u

/** The weight flag that is set while the weight is still changing. */
#define FLAG_CHANGING 0x01u

/** The weight flag that is set when the weight is negative. */
#define FLAG_NEGATIVE 0x02u

/** The number of decimal places from which a weight is in ounces. */
#define OUNCES_DECIMAL_PLACES 3u

/** The index of the state byte in the long timer item. */
#define TIMER_STATE_INDEX 3u

/** The largest timer state value the protocol defines. */
#define TIMER_STATE_MAX 2u

/** The index of the battery byte in the status message. */
#define STATUS_BATTERY_INDEX 1u

/** The bits of the battery and unit bytes that hold the value. Bit 7 is reserved. */
#define STATUS_VALUE_MASK 0x7Fu

/** A unit value that means ounces. */
#define STATUS_UNIT_OUNCES_A 0x01u

/** The other unit value that means ounces. */
#define STATUS_UNIT_OUNCES_B 0x05u

acaia_result acaia_item_reader_init(acaia_item_reader *const reader, const uint8_t *const payload,
                                    const size_t length, const uint8_t timer_length)
{
    if (reader == NULL || (payload == NULL && length > 0u) ||
        (timer_length != ACAIA_TIMER_ITEM_SHORT && timer_length != ACAIA_TIMER_ITEM_LONG)) {
        return ACAIA_ERR_INVALID_ARGUMENT;
    }
    reader->payload = payload;
    reader->timer_length = timer_length;
    reader->position = 0u;
    reader->end = 0u;
    if (length > 0u) {
        /* The items end where the length byte says, or where the payload ends if sooner. */
        const size_t declared = payload[0];
        reader->end = declared < length ? declared : length;
        reader->position = reader->end > 0u ? 1u : 0u;
    }
    return ACAIA_OK;
}

/**
 * The data length of an item.
 *
 * @param id           The item id.
 * @param timer_length The length of the timer item for the model in use.
 * @return The length, or 0 for an id that is not part of the protocol.
 */
static size_t item_length(const uint8_t id, const uint8_t timer_length)
{
    switch (id) {
    case ITEM_WEIGHT:
        return WEIGHT_LENGTH;
    case ITEM_BATTERY:
        return BATTERY_LENGTH;
    case ITEM_TIMER:
        return timer_length;
    case ITEM_KEY:
        return KEY_LENGTH;
    case ITEM_ACKNOWLEDGEMENT:
        return ACKNOWLEDGEMENT_LENGTH;
    default:
        return 0u;
    }
}

/**
 * Decodes the data of a weight item.
 *
 * @param data   The six data bytes.
 * @param weight Receives the weight.
 * @return false when the item has more than 5 decimal places and is not valid.
 */
static bool decode_weight(const uint8_t *const data, acaia_weight *const weight)
{
    const uint8_t decimals = data[WEIGHT_DECIMALS_INDEX];
    if (decimals > ACAIA_MAX_DECIMAL_PLACES) {
        return false;
    }
    const uint8_t flags = data[WEIGHT_FLAGS_INDEX];
    weight->raw = (uint32_t)data[0] | ((uint32_t)data[1] << 8) | ((uint32_t)data[2] << 16) |
                  ((uint32_t)data[3] << 24);
    weight->decimal_places = decimals;
    weight->unit = decimals >= OUNCES_DECIMAL_PLACES ? ACAIA_UNIT_OUNCES : ACAIA_UNIT_GRAMS;
    weight->stable = (flags & FLAG_CHANGING) == 0u;
    weight->negative = (flags & FLAG_NEGATIVE) != 0u;
    return true;
}

/**
 * Decodes the data of a timer item. A state byte with a value the protocol does not define
 * leaves the state unknown.
 *
 * @param data   The data bytes.
 * @param length 3, or 4 with the state byte.
 * @param timer  Receives the reading.
 */
static void decode_timer(const uint8_t *const data, const size_t length, acaia_timer *const timer)
{
    timer->minutes = data[0];
    timer->seconds = data[1];
    timer->tenths = data[2];
    timer->has_state = length > TIMER_STATE_INDEX && data[TIMER_STATE_INDEX] <= TIMER_STATE_MAX;
    timer->state = timer->has_state ? (acaia_timer_state)data[TIMER_STATE_INDEX]
                                    : ACAIA_TIMER_STATE_READY;
}

/**
 * Decodes one item whose data is complete.
 *
 * @param id     The item id.
 * @param data   The data.
 * @param length The data length.
 * @param item   Receives the reading.
 * @return 1 for an item with a reading, 0 for an item passed over, -1 for an item that is not
 *         valid and ends the reading.
 */
static int decode_item(const uint8_t id, const uint8_t *const data, const size_t length,
                       acaia_item *const item)
{
    switch (id) {
    case ITEM_WEIGHT:
        item->kind = ACAIA_ITEM_WEIGHT;
        return decode_weight(data, &item->weight) ? 1 : -1;
    case ITEM_BATTERY:
        item->kind = ACAIA_ITEM_BATTERY;
        item->battery_percent = data[0];
        return 1;
    case ITEM_TIMER:
        item->kind = ACAIA_ITEM_TIMER;
        decode_timer(data, length, &item->timer);
        return 1;
    default:
        return 0;
    }
}

bool acaia_item_reader_next(acaia_item_reader *const reader, acaia_item *const item)
{
    if (reader == NULL || item == NULL) {
        return false;
    }
    while (reader->position < reader->end) {
        const uint8_t *const at = &reader->payload[reader->position];
        const size_t length = item_length(at[0], reader->timer_length);
        const size_t available = reader->end - reader->position - 1u;
        if (length == 0u || available < length) {
            break;
        }
        memset(item, 0, sizeof(*item));
        const int outcome = decode_item(at[0], at + 1, length, item);
        if (outcome < 0) {
            break;
        }
        reader->position += 1u + length;
        if (outcome > 0) {
            return true;
        }
    }
    reader->position = reader->end;
    return false;
}

bool acaia_status_parse(const uint8_t *const payload, const size_t length,
                        const size_t unit_index, acaia_status *const status)
{
    if (payload == NULL || status == NULL || length <= STATUS_BATTERY_INDEX) {
        return false;
    }
    memset(status, 0, sizeof(*status));
    status->battery_percent = (uint8_t)(payload[STATUS_BATTERY_INDEX] & STATUS_VALUE_MASK);
    if (unit_index != ACAIA_NO_UNIT_INDEX && unit_index < length) {
        const uint8_t unit = (uint8_t)(payload[unit_index] & STATUS_VALUE_MASK);
        status->has_unit = true;
        status->unit = (unit == STATUS_UNIT_OUNCES_A || unit == STATUS_UNIT_OUNCES_B)
                           ? ACAIA_UNIT_OUNCES
                           : ACAIA_UNIT_GRAMS;
    }
    return true;
}
