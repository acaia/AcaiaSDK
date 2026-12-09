/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file common.c
 * Result descriptions.
 */

#include "acaia/common.h"

#include "internal.h"

const char *acaia_result_string(const acaia_result result)
{
    switch (result) {
    case ACAIA_OK:
        return "The function succeeded.";
    case ACAIA_ERR_INVALID_ARGUMENT:
        return "An argument is NULL or out of range.";
    case ACAIA_ERR_INVALID_STATE:
        return "The session cannot do this in its current stage.";
    case ACAIA_ERR_NOT_CONNECTED:
        return "The scale is not connected.";
    case ACAIA_ERR_NO_TIMER:
        return "The scale has no timer.";
    case ACAIA_ERR_QUEUE_FULL:
        return "Too many timer commands are waiting to be sent.";
    case ACAIA_ERR_BUSY:
        return "The session was called from inside its own effect callback.";
    default:
        return "Unknown result.";
    }
}
