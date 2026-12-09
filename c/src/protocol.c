/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file protocol.c
 * Checksum, command frames, and helpers for readings. See sections 3, 5, and 6 of the Acaia
 * Open Protocol.
 */

#include "acaia/protocol.h"

#include <string.h>

#include "internal.h"

/** The bytes of a frame before the payload: the header and the message type. */
#define FRAME_PREFIX_LENGTH 3u

/** The bytes of a frame besides the payload: header, message type, and checksum. */
#define FRAME_OVERHEAD 5u

/** The unit of the weight and timer intervals in milliseconds. */
#define TENTH_OF_SECOND_MS 100u

/** The unit of the battery interval in milliseconds. */
#define TEN_SECONDS_MS 10000u

/** The smallest interval in units of the protocol. */
#define INTERVAL_MIN 1u

/** The largest interval in units of the protocol. */
#define INTERVAL_MAX 255u

/** The identification string every application sends: "012345678901234". */
static const uint8_t identity[] = { 0x30, 0x31, 0x32, 0x33, 0x34, 0x35, 0x36, 0x37,
                                    0x38, 0x39, 0x30, 0x31, 0x32, 0x33, 0x34 };

/** The constant payload of the heartbeat. */
static const uint8_t heartbeat_payload[] = { 0x02, 0x00 };

/** The payload of the tare and status request commands. */
static const uint8_t zero_payload[] = { 0x00 };

/**
 * Computes the checksum of a payload whose pointers are known to be valid.
 *
 * @param payload  The payload bytes.
 * @param length   The number of payload bytes.
 * @param checksum Receives the two checksum bytes.
 */
static void checksum_of(const uint8_t *const payload, const size_t length, uint8_t checksum[2])
{
    uint8_t even = 0;
    uint8_t odd = 0;
    for (size_t index = 0; index < length; index++) {
        if (index % 2u == 0u) {
            even = (uint8_t)(even + payload[index]);
        } else {
            odd = (uint8_t)(odd + payload[index]);
        }
    }
    checksum[0] = even;
    checksum[1] = odd;
}

acaia_result acaia_checksum(const uint8_t *const payload, const size_t length,
                            uint8_t checksum[2])
{
    if (checksum == NULL || (payload == NULL && length > 0)) {
        return ACAIA_ERR_INVALID_ARGUMENT;
    }
    checksum_of(payload, length, checksum);
    return ACAIA_OK;
}

void acaia_frame_build(const acaia_command_kind kind, const uint8_t type,
                       const uint8_t *const payload, const size_t payload_length,
                       acaia_command *const command)
{
    memset(command, 0, sizeof(*command));
    command->kind = kind;
    command->bytes[0] = ACAIA_HEADER_0;
    command->bytes[1] = ACAIA_HEADER_1;
    command->bytes[2] = type;
    memcpy(&command->bytes[FRAME_PREFIX_LENGTH], payload, payload_length);
    checksum_of(payload, payload_length, &command->bytes[FRAME_PREFIX_LENGTH + payload_length]);
    command->length = (uint8_t)(FRAME_OVERHEAD + payload_length);
}

acaia_result acaia_command_heartbeat(acaia_command *const command)
{
    if (command == NULL) {
        return ACAIA_ERR_INVALID_ARGUMENT;
    }
    acaia_frame_build(ACAIA_COMMAND_HEARTBEAT, ACAIA_TYPE_HEARTBEAT, heartbeat_payload,
                      sizeof(heartbeat_payload), command);
    return ACAIA_OK;
}

acaia_result acaia_command_identify(acaia_command *const command)
{
    if (command == NULL) {
        return ACAIA_ERR_INVALID_ARGUMENT;
    }
    acaia_frame_build(ACAIA_COMMAND_IDENTIFY, ACAIA_TYPE_IDENTIFY, identity, sizeof(identity),
                      command);
    return ACAIA_OK;
}

/**
 * Converts an interval in milliseconds to units of the protocol, rounding half up and keeping
 * the result between 1 and 255.
 *
 * @param milliseconds The interval.
 * @param unit         The length of one unit in milliseconds.
 * @return The number of units.
 */
static uint8_t interval_units(const uint32_t milliseconds, const uint32_t unit)
{
    const uint32_t whole = milliseconds / unit;
    const uint32_t units = whole + ((milliseconds % unit) >= (unit + 1u) / 2u ? 1u : 0u);
    if (units < INTERVAL_MIN) {
        return (uint8_t)INTERVAL_MIN;
    }
    return (uint8_t)(units > INTERVAL_MAX ? INTERVAL_MAX : units);
}

acaia_result acaia_command_notification_request(const acaia_intervals *const intervals,
                                                acaia_command *const command)
{
    if (intervals == NULL || command == NULL) {
        return ACAIA_ERR_INVALID_ARGUMENT;
    }
    const uint8_t payload[] = { 0x09, 0x00, interval_units(intervals->weight_ms, TENTH_OF_SECOND_MS),
                                0x01, interval_units(intervals->battery_ms, TEN_SECONDS_MS),
                                0x02, interval_units(intervals->timer_ms, TENTH_OF_SECOND_MS),
                                0x03, 0x04 };
    acaia_frame_build(ACAIA_COMMAND_NOTIFICATION_REQUEST, ACAIA_TYPE_EVENT, payload,
                      sizeof(payload), command);
    return ACAIA_OK;
}

acaia_result acaia_command_tare(acaia_command *const command)
{
    if (command == NULL) {
        return ACAIA_ERR_INVALID_ARGUMENT;
    }
    acaia_frame_build(ACAIA_COMMAND_TARE, ACAIA_TYPE_TARE, zero_payload, sizeof(zero_payload),
                      command);
    return ACAIA_OK;
}

acaia_result acaia_command_timer(const acaia_timer_action action, const uint8_t counter,
                                 acaia_command *const command)
{
    if (command == NULL || (action != ACAIA_TIMER_START && action != ACAIA_TIMER_RESET &&
                            action != ACAIA_TIMER_STOP)) {
        return ACAIA_ERR_INVALID_ARGUMENT;
    }
    const uint8_t payload[] = { counter, (uint8_t)action };
    acaia_frame_build(ACAIA_COMMAND_TIMER, ACAIA_TYPE_TIMER, payload, sizeof(payload), command);
    return ACAIA_OK;
}

acaia_result acaia_command_status_request(acaia_command *const command)
{
    if (command == NULL) {
        return ACAIA_ERR_INVALID_ARGUMENT;
    }
    acaia_frame_build(ACAIA_COMMAND_STATUS_REQUEST, ACAIA_TYPE_STATUS_REQUEST, zero_payload,
                      sizeof(zero_payload), command);
    return ACAIA_OK;
}

double acaia_weight_value(const acaia_weight *const weight)
{
    if (weight == NULL) {
        return 0.0;
    }
    double value = (double)weight->raw;
    for (uint8_t place = 0; place < weight->decimal_places; place++) {
        value /= 10.0;
    }
    return (weight->negative && weight->raw != 0u) ? -value : value;
}

uint32_t acaia_timer_elapsed_tenths(const acaia_timer *const timer)
{
    if (timer == NULL) {
        return 0u;
    }
    return ((uint32_t)timer->minutes * 60u + timer->seconds) * 10u + timer->tenths;
}
