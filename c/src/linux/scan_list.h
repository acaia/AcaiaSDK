/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file scan_list.h
 * Building the result of a scan from the devices BlueZ lists. Independent of D-Bus, so that it
 * can be tested alone. Not installed.
 */

#ifndef ACAIA_LINUX_SCAN_LIST_H
#define ACAIA_LINUX_SCAN_LIST_H

#include <stdbool.h>
#include <stdint.h>

#include "../visibility.h"

#include "acaia/linux.h"

/** One device as BlueZ lists it. */
typedef struct acaia_scan_device {
    /** The address, or NULL when BlueZ gave none. */
    const char *address;

    /** The name, or NULL when the device has none yet. */
    const char *name;

    /** Whether the device was heard advertising while discovery ran: BlueZ lists its RSSI. */
    bool has_rssi;

    /** The signal strength in dBm, when `has_rssi`. */
    int16_t rssi;
} acaia_scan_device;

/** The scales of one scan window. */
typedef struct acaia_scan_list {
    acaia_linux_scale scales[ACAIA_LINUX_SCAN_MAX_SCALES]; /**< Strongest signal first. */
    size_t count;     /**< The number of entries of `scales`. */
    bool truncated;   /**< Whether a scale was left out because the list was full. */
} acaia_scan_list;

/**
 * Empties a list.
 *
 * @param list The list.
 */
ACAIA_INTERNAL
void acaia_scan_list_clear(acaia_scan_list *list);

/**
 * Offers a device to a list. A supported scale that was heard is added, in order of signal
 * strength, strongest first. Other devices are left out. A device already in the list keeps one
 * entry, with the stronger signal. When the list is full, the weakest scale is left out and
 * `truncated` is set.
 *
 * @param list   The list.
 * @param device The device.
 */
ACAIA_INTERNAL
void acaia_scan_list_offer(acaia_scan_list *list, const acaia_scan_device *device);

#endif /* ACAIA_LINUX_SCAN_LIST_H */
