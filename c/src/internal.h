/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file internal.h
 * Declarations shared by the sources of the core library. Not installed.
 */

#ifndef ACAIA_INTERNAL_H
#define ACAIA_INTERNAL_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "visibility.h"

#include "acaia/common.h"
#include "acaia/model.h"
#include "acaia/protocol.h"

/** Message type of the heartbeat command. */
#define ACAIA_TYPE_HEARTBEAT 0x00u

/** Message type of the tare command. */
#define ACAIA_TYPE_TARE 0x04u

/** Message type of the status request command. */
#define ACAIA_TYPE_STATUS_REQUEST 0x06u

/** Message type of the status message. */
#define ACAIA_TYPE_STATUS 0x08u

/** Message type of the identify command. */
#define ACAIA_TYPE_IDENTIFY 0x0Bu

/** Message type of the notification request and of the event message. */
#define ACAIA_TYPE_EVENT 0x0Cu

/** Message type of the timer command and of the timer message. */
#define ACAIA_TYPE_TIMER 0x0Du

/** The payload length of the timer message, which has no length byte. */
#define ACAIA_TIMER_MESSAGE_LENGTH 2u

/** The length of the timer item on models that send no state byte. */
#define ACAIA_TIMER_ITEM_SHORT 3u

/** The length of the timer item on models that send a state byte. */
#define ACAIA_TIMER_ITEM_LONG 4u

/**
 * Builds a frame from a message type and a payload. The caller guarantees that the frame fits.
 *
 * @param kind           What the command does.
 * @param type           The message type.
 * @param payload        The payload.
 * @param payload_length The number of payload bytes, at most `ACAIA_COMMAND_MAX_LENGTH - 5`.
 * @param command        Receives the frame.
 */
ACAIA_INTERNAL
void acaia_frame_build(acaia_command_kind kind, uint8_t type, const uint8_t *payload,
                       size_t payload_length, acaia_command *command);

/**
 * Whether a model value is one of the supported models (not `ACAIA_MODEL_NONE`).
 *
 * @param model A value.
 * @return true for a supported model.
 */
ACAIA_INTERNAL
bool acaia_model_is_supported(acaia_model model);

/**
 * The length of the timer item a model sends: 4 on Onyx, 3 otherwise.
 *
 * @param model A supported model.
 * @return 3 or 4.
 */
ACAIA_INTERNAL
uint8_t acaia_model_timer_length(acaia_model model);

/**
 * The offset of the unit byte in the status message of a model.
 *
 * @param model A supported model.
 * @return 2 or 4, or `ACAIA_NO_UNIT_INDEX` for Onyx.
 */
ACAIA_INTERNAL
uint8_t acaia_model_status_unit_index(acaia_model model);

/**
 * Whether a model takes the decimal places of the weight from the status unit: Cinco and Pyxis.
 *
 * @param model A supported model.
 * @return true for Cinco and Pyxis.
 */
ACAIA_INTERNAL
bool acaia_model_decimals_from_status(acaia_model model);

/**
 * Whether a model sends timer messages that give the timer state: Pyxis2.
 *
 * @param model A supported model.
 * @return true for Pyxis2.
 */
ACAIA_INTERNAL
bool acaia_model_sends_timer_messages(acaia_model model);

#endif /* ACAIA_INTERNAL_H */
