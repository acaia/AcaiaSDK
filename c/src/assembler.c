/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file assembler.c
 * Finds frames in the stream of notification values. See section 3.2 of the Acaia Open Protocol.
 */

#include "acaia/protocol.h"

#include <string.h>

#include "internal.h"

/** The number of header bytes. */
#define HEADER_LENGTH 2u

/** The bytes before the payload: header and message type. */
#define PREFIX_LENGTH 3u

/** The number of checksum bytes. */
#define CHECKSUM_LENGTH 2u

/** What the bytes after a header say about the payload length. */
typedef enum length_outcome {
    /** The length is known. */
    LENGTH_KNOWN,

    /** More bytes are needed to read the length. */
    LENGTH_NEEDS_BYTES,

    /** The message type is not one an application receives: skip the header. */
    LENGTH_UNLISTED_TYPE,

    /** The length byte is zero: reject the candidate. */
    LENGTH_ZERO
} length_outcome;

/** The outcome of examining the buffered bytes once. */
typedef struct step {
    /** true when more bytes are needed before examination can continue. */
    bool wait;

    /** The number of bytes to remove from the front of the buffer. */
    size_t consumed;

    /** Whether `frame` is to be reported. */
    bool has_output;

    /** The frame or rejection to report. Its payload points into the buffer. */
    acaia_frame frame;
} step;

acaia_result acaia_assembler_init(acaia_assembler *const assembler)
{
    if (assembler == NULL) {
        return ACAIA_ERR_INVALID_ARGUMENT;
    }
    memset(assembler, 0, sizeof(*assembler));
    return ACAIA_OK;
}

/**
 * Finds the first frame header in the buffered bytes.
 *
 * @param bytes The bytes.
 * @param count The number of bytes.
 * @return The index of the header, or `count` when there is none.
 */
static size_t header_index(const uint8_t *const bytes, const size_t count)
{
    for (size_t index = 0; index + 1u < count; index++) {
        if (bytes[index] == ACAIA_HEADER_0 && bytes[index + 1u] == ACAIA_HEADER_1) {
            return index;
        }
    }
    return count;
}

/**
 * Builds the step that drops the two header bytes of the candidate at `start`.
 *
 * @param start  The index of the candidate header.
 * @param report Whether to report the rejection.
 * @param error  Why it was rejected. Used only when `report` is true.
 * @return The step.
 */
static step reject(const size_t start, const bool report, const acaia_frame_error error)
{
    step result;
    memset(&result, 0, sizeof(result));
    result.consumed = start + HEADER_LENGTH;
    result.has_output = report;
    result.frame.valid = false;
    result.frame.error = error;
    return result;
}

/**
 * Builds the step that waits for more bytes, keeping those from `start` on.
 *
 * @param start The number of leading bytes to drop.
 * @return The step.
 */
static step wait_from(const size_t start)
{
    step result;
    memset(&result, 0, sizeof(result));
    result.wait = true;
    result.consumed = start;
    return result;
}

/**
 * Reads the payload length of the candidate frame that starts at `candidate`.
 *
 * @param candidate The candidate, beginning with its header.
 * @param available The number of bytes from the header on.
 * @param length    Receives the payload length.
 * @return What the bytes say. `length` is set only for `LENGTH_KNOWN`.
 */
static length_outcome payload_length(const uint8_t *const candidate, const size_t available,
                          size_t *const length)
{
    const uint8_t type = candidate[HEADER_LENGTH];
    if (type == ACAIA_TYPE_TIMER) {
        *length = ACAIA_TIMER_MESSAGE_LENGTH;
        return LENGTH_KNOWN;
    }
    if (type != ACAIA_TYPE_EVENT && type != ACAIA_TYPE_STATUS) {
        return LENGTH_UNLISTED_TYPE;
    }
    if (available <= PREFIX_LENGTH) {
        return LENGTH_NEEDS_BYTES;
    }
    *length = candidate[PREFIX_LENGTH];
    return *length == 0u ? LENGTH_ZERO : LENGTH_KNOWN;
}

/**
 * Examines the buffered bytes once, following the steps of section 3.2.
 *
 * @param bytes The buffered bytes.
 * @param count The number of bytes.
 * @return What to do next.
 */
static step examine(const uint8_t *const bytes, const size_t count)
{
    const size_t start = header_index(bytes, count);
    if (start == count) {
        /* Keep a final header byte: the second one can arrive in the next notification. */
        const bool keep_last = count > 0u && bytes[count - 1u] == ACAIA_HEADER_0;
        return wait_from(keep_last ? count - 1u : count);
    }
    const uint8_t *const candidate = &bytes[start];
    const size_t available = count - start;
    if (available < PREFIX_LENGTH) {
        return wait_from(start);
    }
    size_t length = 0;
    switch (payload_length(candidate, available, &length)) {
    case LENGTH_NEEDS_BYTES:
        return wait_from(start);
    case LENGTH_UNLISTED_TYPE:
        return reject(start, false, ACAIA_FRAME_ERROR_LENGTH);
    case LENGTH_ZERO:
        return reject(start, true, ACAIA_FRAME_ERROR_LENGTH);
    case LENGTH_KNOWN:
    default:
        break;
    }
    const size_t total = PREFIX_LENGTH + length + CHECKSUM_LENGTH;
    if (available < total) {
        return wait_from(start);
    }
    const uint8_t *const payload = &candidate[PREFIX_LENGTH];
    uint8_t expected[CHECKSUM_LENGTH];
    if (acaia_checksum(payload, length, expected) != ACAIA_OK ||
        memcmp(expected, &payload[length], CHECKSUM_LENGTH) != 0) {
        return reject(start, true, ACAIA_FRAME_ERROR_CHECKSUM);
    }
    step result = wait_from(start + total);
    result.wait = false;
    result.has_output = true;
    result.frame.valid = true;
    result.frame.type = candidate[HEADER_LENGTH];
    result.frame.payload = payload;
    result.frame.payload_length = length;
    return result;
}

/**
 * Removes bytes from the front of the buffer.
 *
 * @param assembler The assembler.
 * @param count     The number of bytes to remove. More than the number buffered empties it.
 */
static void consume(acaia_assembler *const assembler, const size_t count)
{
    const size_t removed = count < assembler->count ? count : assembler->count;
    const size_t remaining = assembler->count - removed;
    memmove(assembler->buffer, &assembler->buffer[removed], remaining);
    assembler->count = remaining;
}

/**
 * Reports every frame the buffered bytes hold, until more bytes are needed.
 *
 * Each frame is copied out and removed from the buffer before it is reported, so that the
 * callback finds the assembler in a consistent state: it may empty it or feed it again.
 *
 * @param assembler The assembler.
 * @param on_frame  Receives the frames.
 * @param context   Passed to `on_frame`.
 */
static void drain(acaia_assembler *const assembler, const acaia_frame_fn on_frame,
                  void *const context)
{
    uint8_t payload[ACAIA_MAX_PAYLOAD_LENGTH];
    for (;;) {
        step next = examine(assembler->buffer, assembler->count);
        if (next.frame.payload_length > 0u) {
            memcpy(payload, next.frame.payload, next.frame.payload_length);
            next.frame.payload = payload;
        }
        consume(assembler, next.consumed);
        if (next.has_output) {
            on_frame(context, &next.frame);
        }
        if (next.wait) {
            return;
        }
    }
}

acaia_result acaia_assembler_feed(acaia_assembler *const assembler, const uint8_t *bytes,
                                  size_t length, const acaia_frame_fn on_frame,
                                  void *const context)
{
    if (assembler == NULL || on_frame == NULL || (bytes == NULL && length > 0u) ||
        assembler->count >= ACAIA_ASSEMBLER_CAPACITY) {
        return ACAIA_ERR_INVALID_ARGUMENT;
    }
    while (length > 0u) {
        /* After drain(), the buffer holds less than one frame, so there is always room. */
        const size_t room = ACAIA_ASSEMBLER_CAPACITY - assembler->count;
        const size_t taken = length < room ? length : room;
        memcpy(&assembler->buffer[assembler->count], bytes, taken);
        assembler->count += taken;
        bytes += taken;
        length -= taken;
        drain(assembler, on_frame, context);
    }
    return ACAIA_OK;
}
