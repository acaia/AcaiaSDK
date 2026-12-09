/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file scan_list.c
 * Building the result of a scan from the devices BlueZ lists.
 */

#include "scan_list.h"

#include <stdio.h>
#include <string.h>

void acaia_scan_list_clear(acaia_scan_list *const result)
{
    result->count = 0u;
    result->truncated = false;
}

/**
 * Removes the entry at an index, keeping the order of the others.
 *
 * @param result The list.
 * @param index  The index of the entry.
 */
static void remove_at(acaia_scan_list *const result, const size_t index)
{
    memmove(&result->scales[index], &result->scales[index + 1u],
            (result->count - index - 1u) * sizeof(result->scales[0]));
    result->count--;
}

/**
 * Handles a device whose address is already in the list: keeps the stronger signal.
 *
 * @param result The list.
 * @param device The device.
 * @return true when the address was in the list. Its entry has then been removed when the new
 *         signal is stronger, so that the device can be inserted again at its new place.
 */
static bool replace_duplicate(acaia_scan_list *const result,
                              const acaia_scan_device *const device)
{
    for (size_t index = 0; index < result->count; index++) {
        if (strcmp(result->scales[index].address, device->address) == 0) {
            if (device->rssi > result->scales[index].rssi) {
                remove_at(result, index);
                return false;
            }
            return true;
        }
    }
    return false;
}

/**
 * Inserts a scale at its place in order of signal strength, dropping the weakest scale when the
 * list is full.
 *
 * @param result The list.
 * @param scale  The scale.
 */
static void insert_by_strength(acaia_scan_list *const result,
                               const acaia_linux_scale *const scale)
{
    size_t place = 0u;
    while (place < result->count && result->scales[place].rssi >= scale->rssi) {
        place++;
    }
    if (place == ACAIA_LINUX_SCAN_MAX_SCALES) {
        result->truncated = true; /* Weaker than every scale of a full list. */
        return;
    }
    if (result->count == ACAIA_LINUX_SCAN_MAX_SCALES) {
        result->truncated = true;
        result->count--; /* The weakest scale makes room. */
    }
    memmove(&result->scales[place + 1u], &result->scales[place],
            (result->count - place) * sizeof(result->scales[0]));
    result->scales[place] = *scale;
    result->count++;
}

void acaia_scan_list_offer(acaia_scan_list *const result,
                           const acaia_scan_device *const device)
{
    if (device->address == NULL || device->name == NULL || !device->has_rssi ||
        strlen(device->address) >= ACAIA_LINUX_ADDRESS_SIZE) {
        return;
    }
    const size_t name_length = strlen(device->name);
    const acaia_model model = acaia_model_from_name(device->name, name_length);
    if (model == ACAIA_MODEL_NONE) {
        return;
    }
    if (replace_duplicate(result, device)) {
        return;
    }
    acaia_linux_scale scale;
    memset(&scale, 0, sizeof(scale));
    snprintf(scale.address, sizeof(scale.address), "%s", device->address);
    snprintf(scale.name, sizeof(scale.name), "%s", device->name);
    scale.model = model;
    scale.needs_heartbeat = acaia_name_needs_heartbeat(device->name, name_length);
    scale.rssi = device->rssi;
    insert_by_strength(result, &scale);
}
