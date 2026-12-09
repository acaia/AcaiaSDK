/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file test_scan_logic.c
 * Tests of the parts of a scan that need no D-Bus: building the list of a window from the
 * devices BlueZ lists, and the timing of the windows.
 */

#include <stdio.h>
#include <string.h>

#include "scan_list.h"
#include "scan_window.h"

/** The number of checks that failed. */
static unsigned failures;

/** The number of checks run. */
static unsigned checks;

/** Checks a condition and prints it when it fails. */
#define CHECK(condition) check((condition) ? 1 : 0, __LINE__, #condition)

/**
 * Records one check.
 *
 * @param passed     Whether it passed.
 * @param line       The line of the check.
 * @param expression The checked expression.
 */
static void check(const int passed, const int line, const char *const expression)
{
    checks++;
    if (!passed) {
        failures++;
        printf("    FAILED line %d: %s\n", line, expression);
    }
}

/**
 * Offers a device that was heard.
 *
 * @param result  The result.
 * @param address The address.
 * @param name    The name, or NULL.
 * @param rssi    The signal strength.
 */
static void offer(acaia_scan_list *const result, const char *const address,
                  const char *const name, const int rssi)
{
    acaia_scan_device device;
    device.address = address;
    device.name = name;
    device.has_rssi = true;
    device.rssi = (int16_t)rssi;
    acaia_scan_list_offer(result, &device);
}

/**
 * Whether the scales of a result are ordered by signal strength, strongest first, with no address
 * twice.
 *
 * @param result The result.
 * @return true when they are.
 */
static bool ordered_and_unique(const acaia_scan_list *const result)
{
    for (size_t index = 0; index < result->count; index++) {
        if (index > 0u && result->scales[index - 1u].rssi < result->scales[index].rssi) {
            return false;
        }
        for (size_t other = index + 1u; other < result->count; other++) {
            if (strcmp(result->scales[index].address, result->scales[other].address) == 0) {
                return false;
            }
        }
    }
    return true;
}

/** Only supported scales that were heard are listed, strongest first. */
static void test_filters_and_orders(void)
{
    static acaia_scan_list result;
    acaia_scan_list_clear(&result);
    offer(&result, "AA:BB:CC:DD:EE:01", "PEARLS-1A2B", -60);
    offer(&result, "AA:BB:CC:DD:EE:02", "LUNAR-1234", -70);
    offer(&result, "AA:BB:CC:DD:EE:03", "PEARL-5678", -50);
    offer(&result, "11:22:33:44:55:66", "Phone", -40);
    offer(&result, "11:22:33:44:55:67", NULL, -40);
    offer(&result, NULL, "CINCO-1234", -40);
    acaia_scan_device unheard = { "AA:BB:CC:DD:EE:04", "PYXIS-1234", false, 0 };
    acaia_scan_list_offer(&result, &unheard);
    CHECK(result.count == 3u);
    CHECK(!result.truncated);
    CHECK(ordered_and_unique(&result));
    CHECK(strcmp(result.scales[0].address, "AA:BB:CC:DD:EE:03") == 0);
    CHECK(strcmp(result.scales[1].name, "PEARLS-1A2B") == 0);
    CHECK(result.scales[1].model == ACAIA_MODEL_PEARL_S);
    CHECK(result.scales[2].rssi == -70);
}

/** A device offered twice keeps one entry, with the stronger signal. */
static void test_no_duplicates(void)
{
    static acaia_scan_list result;
    acaia_scan_list_clear(&result);
    offer(&result, "AA:BB:CC:DD:EE:01", "PEARLS-1A2B", -60);
    offer(&result, "AA:BB:CC:DD:EE:02", "LUNAR-1234", -70);
    offer(&result, "AA:BB:CC:DD:EE:02", "LUNAR-1234", -80);
    CHECK(result.count == 2u && !result.truncated);
    CHECK(result.scales[1].rssi == -70);
    offer(&result, "AA:BB:CC:DD:EE:02", "LUNAR-1234", -40);
    CHECK(result.count == 2u && !result.truncated);
    CHECK(strcmp(result.scales[0].address, "AA:BB:CC:DD:EE:02") == 0);
    CHECK(result.scales[0].rssi == -40);
    CHECK(ordered_and_unique(&result));
}

/** A full list keeps the strongest scales and says that it was truncated. */
static void test_capacity_keeps_strongest(void)
{
    static acaia_scan_list result;
    char address[ACAIA_LINUX_ADDRESS_SIZE];
    acaia_scan_list_clear(&result);
    const unsigned heard = ACAIA_LINUX_SCAN_MAX_SCALES + 10u;
    for (unsigned index = 0u; index < heard; index++) {
        /* Alternate weak and strong, so that the cut cannot rely on the order of arrival. */
        const int rssi = index % 2u == 0u ? -100 + (int)(index / 2u) : -30 - (int)(index / 2u);
        snprintf(address, sizeof(address), "AA:BB:CC:DD:%02X:%02X", index >> 8, index & 0xFFu);
        offer(&result, address, "LUNAR-1234", rssi);
    }
    CHECK(result.count == ACAIA_LINUX_SCAN_MAX_SCALES);
    CHECK(result.truncated);
    CHECK(ordered_and_unique(&result));
    CHECK(result.scales[0].rssi == -30);
    /* The 10 weakest of the 42 are left out: -100 to -91. */
    CHECK(result.scales[ACAIA_LINUX_SCAN_MAX_SCALES - 1u].rssi == -90);
    offer(&result, "AA:BB:CC:DD:FF:FF", "PEARL-0000", -200);
    CHECK(result.count == ACAIA_LINUX_SCAN_MAX_SCALES && result.truncated);
    CHECK(result.scales[ACAIA_LINUX_SCAN_MAX_SCALES - 1u].rssi == -90);
}

/** Clearing empties the list. */
static void test_clear(void)
{
    static acaia_scan_list result;
    acaia_scan_list_clear(&result);
    offer(&result, "AA:BB:CC:DD:EE:01", "PEARLS-1A2B", -60);
    result.truncated = true;
    acaia_scan_list_clear(&result);
    CHECK(result.count == 0u && !result.truncated);
    offer(&result, "AA:BB:CC:DD:EE:01", "PEARLS-1A2B", -60);
    CHECK(result.count == 1u);
}

/** NULL options and a duration of 0 mean the defaults; a duration too long is refused. */
static void test_window_options(void)
{
    acaia_linux_scan_options resolved;
    acaia_linux_scan_options options = { 0u, true };
    CHECK(acaia_scan_window_options(NULL, &resolved));
    CHECK(resolved.duration_ms == ACAIA_LINUX_DEFAULT_SCAN_DURATION_MS && !resolved.continuous);
    CHECK(acaia_scan_window_options(&options, &resolved));
    CHECK(resolved.duration_ms == ACAIA_LINUX_DEFAULT_SCAN_DURATION_MS && resolved.continuous);
    options.duration_ms = ACAIA_LINUX_MAX_SCAN_DURATION_MS;
    CHECK(acaia_scan_window_options(&options, &resolved));
    CHECK(resolved.duration_ms == ACAIA_LINUX_MAX_SCAN_DURATION_MS);
    options.duration_ms = ACAIA_LINUX_MAX_SCAN_DURATION_MS + 1u;
    CHECK(!acaia_scan_window_options(&options, &resolved));
}

/** A single scan has one window: one list, then no scan. */
static void test_window_single(void)
{
    acaia_scan_window window;
    const acaia_linux_scan_options options = { 1000u, false };
    memset(&window, 0, sizeof(window));
    CHECK(!acaia_scan_window_due(&window, 0u));
    acaia_scan_window_start(&window, &options, 0xFFFFFF00u); /* Across the wrap of the clock. */
    CHECK(window.running);
    CHECK(acaia_scan_window_time_left(&window, 0xFFFFFF00u) == 1000u);
    CHECK(!acaia_scan_window_due(&window, 0xFFFFFF00u + 999u));
    CHECK(acaia_scan_window_time_left(&window, 0xFFFFFF00u + 999u) == 1u);
    CHECK(acaia_scan_window_due(&window, 0xFFFFFF00u + 1000u));
    CHECK(acaia_scan_window_due(&window, 0xFFFFFF00u + 5000u)); /* Late processing. */
    CHECK(acaia_scan_window_next(&window, ACAIA_LINUX_OK, 0xFFFFFF00u + 1000u));
    CHECK(!window.running);
    CHECK(!acaia_scan_window_due(&window, 0xFFFFFF00u + 3000u));
}

/** A continuous scan starts a new window after each list, until it is stopped. */
static void test_window_continuous(void)
{
    acaia_scan_window window;
    const acaia_linux_scan_options options = { 500u, true };
    memset(&window, 0, sizeof(window));
    acaia_scan_window_start(&window, &options, 100u);
    CHECK(acaia_scan_window_due(&window, 600u));
    CHECK(!acaia_scan_window_next(&window, ACAIA_LINUX_OK, 620u));
    CHECK(window.running);
    CHECK(!acaia_scan_window_due(&window, 1119u)); /* The next window counts from its start. */
    CHECK(acaia_scan_window_due(&window, 1120u));
    CHECK(!acaia_scan_window_next(&window, ACAIA_LINUX_OK, 1120u));
    acaia_scan_window_stop(&window);
    CHECK(!window.running);
    CHECK(!acaia_scan_window_due(&window, 5000u));
}

/** An error ends a continuous scan. */
static void test_window_error(void)
{
    acaia_scan_window window;
    const acaia_linux_scan_options options = { 500u, true };
    memset(&window, 0, sizeof(window));
    acaia_scan_window_start(&window, &options, 0u);
    CHECK(acaia_scan_window_next(&window, ACAIA_LINUX_BLUETOOTH_POWERED_OFF, 500u));
    CHECK(!window.running);
}

/**
 * Runs the tests.
 *
 * @return 0 when every check passed.
 */
int main(void)
{
    test_filters_and_orders();
    test_no_duplicates();
    test_capacity_keeps_strongest();
    test_clear();
    test_window_options();
    test_window_single();
    test_window_continuous();
    test_window_error();
    printf("scan logic: %u checks, %u failed\n", checks, failures);
    return failures == 0u ? 0 : 1;
}
