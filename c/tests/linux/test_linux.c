/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file test_linux.c
 * Tests of the Linux transport against the mock of BlueZ in mock_bluez.py, on a private bus.
 * run_mock_tests.sh starts the bus and the mock, then this program.
 */

#define _POSIX_C_SOURCE 200809L

#include <stdarg.h>
#include <stdio.h>
#include <string.h>

#include <systemd/sd-bus.h>

#include "acaia/acaia.h"
#include "acaia/linux.h"

/** The number of checks that failed. */
static unsigned failures;

/** The number of checks run. */
static unsigned checks;

/** Checks a condition and prints it when it fails. */
#define CHECK(condition) check((condition) ? 1 : 0, __LINE__, #condition)

/** The most results a test keeps. */
#define RESULTS_MAX 8u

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

/** A scan result as a callback received it, copied. */
typedef struct kept_result {
    acaia_linux_scale scales[ACAIA_LINUX_SCAN_MAX_SCALES]; /**< The scales. */
    size_t count;                                          /**< Their number. */
    bool truncated;                                        /**< As reported. */
    bool finished;                                         /**< As reported. */
    acaia_linux_error error;                               /**< As reported. */
    acaia_time_ms at;                                      /**< When it arrived. */
} kept_result;

/** What the callbacks saw, and what they are to do. */
typedef struct observed {
    acaia_linux *handle;                  /**< The transport. */
    kept_result results[RESULTS_MAX];     /**< The scan results received. */
    unsigned result_count;                /**< Their number. */
    bool probe;                           /**< Try the refused calls at the next result. */
    acaia_linux_error refused[4];         /**< close, connect, process, wait from a callback. */
    bool restart;                         /**< Start a new scan from the next result. */
    acaia_linux_error restarted;          /**< What that start returned. */
    unsigned stop_at;                     /**< Stop the scan at this result number, or 0. */
    unsigned notifications;               /**< Notifications received. */
    acaia_linux_error close_in_notification; /**< acaia_linux_close from a notification. */
    acaia_linux_error write_in_notification; /**< acaia_linux_write from a notification. */
} observed;

/**
 * Tries the calls a callback must not make.
 *
 * @param seen The observations.
 */
static void probe_refused(observed *const seen)
{
    seen->probe = false;
    seen->refused[0] = acaia_linux_close(seen->handle);
    seen->refused[1] = acaia_linux_connect(seen->handle, "AA:BB:CC:DD:EE:01", 1000u);
    seen->refused[2] = acaia_linux_process(seen->handle);
    seen->refused[3] = acaia_linux_wait(seen->handle, 10);
}

/**
 * Keeps a scan result, and does what the test asked for.
 *
 * @param context The observations.
 * @param result  The result.
 */
static void on_scan_result(void *const context, const acaia_linux_scan_result *const result)
{
    observed *const seen = (observed *)context;
    if (seen->result_count < RESULTS_MAX) {
        kept_result *const kept = &seen->results[seen->result_count];
        kept->count = result->count;
        if (result->count > 0u) {
            memcpy(kept->scales, result->scales, result->count * sizeof(result->scales[0]));
        }
        kept->truncated = result->truncated;
        kept->finished = result->finished;
        kept->error = result->error;
        kept->at = acaia_linux_now();
    }
    seen->result_count++;
    if (seen->probe) {
        probe_refused(seen);
    }
    if (seen->restart) {
        const acaia_linux_scan_options options = { 300u, false };
        seen->restart = false;
        seen->restarted = acaia_linux_scan_start(seen->handle, &options);
    }
    if (seen->stop_at == seen->result_count) {
        CHECK(acaia_linux_scan_stop(seen->handle) == ACAIA_LINUX_OK);
    }
}

/**
 * Counts a notification, and tries to close the handle and to write from the callback.
 *
 * @param context The observations.
 * @param bytes   The value.
 * @param length  Its length.
 */
static void on_notification(void *const context, const uint8_t *const bytes, const size_t length)
{
    observed *const seen = (observed *)context;
    (void)bytes;
    (void)length;
    seen->notifications++;
    if (seen->notifications == 1u) {
        acaia_command tare;
        seen->close_in_notification = acaia_linux_close(seen->handle);
        seen->write_in_notification = acaia_command_tare(&tare) == ACAIA_OK
                                          ? acaia_linux_write(seen->handle, tare.bytes, tare.length)
                                          : ACAIA_LINUX_SYSTEM_ERROR;
    }
}

/**
 * Calls a method of the mock's control object.
 *
 * @param member    The method.
 * @param reply     Receives the reply, or NULL.
 * @param signature The signature of the arguments.
 * @param ...       The arguments.
 * @return The result of the call.
 */
static int call_mock(const char *const member, sd_bus_message **const reply,
                     const char *const signature, ...);

/**
 * Reads a counter of the mock.
 *
 * @param key The counter, such as "GetAll" or "Disconnect AA:BB:CC:DD:EE:02".
 * @return Its value, 0 when absent.
 */
static unsigned counter(const char *const key)
{
    sd_bus_message *reply = NULL;
    unsigned found = 0;
    int result = call_mock("Counters", &reply, "");
    if (result >= 0) {
        result = sd_bus_message_enter_container(reply, 'a', "{su}");
    }
    while (result >= 0 && sd_bus_message_enter_container(reply, 'e', "su") > 0) {
        const char *name = NULL;
        uint32_t value = 0;
        result = sd_bus_message_read(reply, "su", &name, &value);
        found = (result >= 0 && strcmp(name, key) == 0) ? value : found;
        result = result >= 0 ? sd_bus_message_exit_container(reply) : result;
    }
    CHECK(result >= 0);
    sd_bus_message_unref(reply);
    return found;
}

static int call_mock(const char *const member, sd_bus_message **const reply,
                     const char *const signature, ...)
{
    sd_bus *bus = NULL;
    sd_bus_message *call = NULL;
    sd_bus_error error = SD_BUS_ERROR_NULL;
    va_list arguments;
    int result = sd_bus_open_system(&bus);
    if (result >= 0) {
        result = sd_bus_message_new_method_call(bus, &call, "org.bluez", "/co/acaia/mock",
                                                "co.acaia.Mock", member);
    }
    if (result >= 0) {
        va_start(arguments, signature);
        result = sd_bus_message_appendv(call, signature, arguments);
        va_end(arguments);
    }
    if (result >= 0) {
        result = sd_bus_call(bus, call, 0, &error, reply);
    }
    sd_bus_error_free(&error);
    sd_bus_message_unref(call);
    sd_bus_flush_close_unref(bus);
    return result;
}

/**
 * Runs the event loop until a number of results has arrived, or a time has passed.
 *
 * @param seen    The observations.
 * @param results The number of results to wait for.
 * @param limit   The longest wait in milliseconds.
 */
static void run_until(observed *const seen, const unsigned results, const acaia_time_ms limit)
{
    const acaia_time_ms end = acaia_linux_now() + limit;
    while (seen->result_count < results && (int32_t)(end - acaia_linux_now()) > 0) {
        /* While a scan runs, wait without a limit: the wait must wake up by itself for the end
         * of the window. */
        CHECK(acaia_linux_wait(seen->handle, acaia_linux_is_scanning(seen->handle) ? -1 : 20) ==
              ACAIA_LINUX_OK);
    }
}

/**
 * Whether a list holds an address.
 *
 * @param kept    The list.
 * @param address The address.
 * @return The number of entries with that address.
 */
static unsigned entries_of(const kept_result *const kept, const char *const address)
{
    unsigned found = 0;
    for (size_t index = 0; index < kept->count; index++) {
        found += strcmp(kept->scales[index].address, address) == 0 ? 1u : 0u;
    }
    return found;
}

/**
 * Checks the list the mock gives: the strongest 32 of 44 scales heard, in order, each once.
 *
 * @param kept The list.
 */
static void check_full_list(const kept_result *const kept)
{
    CHECK(kept->error == ACAIA_LINUX_OK);
    CHECK(kept->count == ACAIA_LINUX_SCAN_MAX_SCALES);
    CHECK(kept->truncated);
    CHECK(strcmp(kept->scales[0].address, "AA:BB:CC:DD:EE:03") == 0);
    CHECK(strcmp(kept->scales[1].name, "PEARLS-1A2B") == 0 && kept->scales[1].rssi == -60);
    CHECK(strcmp(kept->scales[2].address, "AA:BB:CC:DD:EE:02") == 0);
    CHECK(strcmp(kept->scales[3].name, "CINCO-1234") == 0);
    CHECK(kept->scales[3].model == ACAIA_MODEL_CINCO);
    CHECK(kept->scales[ACAIA_LINUX_SCAN_MAX_SCALES - 1u].rssi == -95);
    CHECK(entries_of(kept, "AA:BB:CC:DD:EE:06") == 0u); /* Known, not heard. */
    CHECK(entries_of(kept, "AA:BB:CC:DD:EE:07") == 0u); /* Connected, not heard. */
    for (size_t index = 0; index < kept->count; index++) {
        CHECK(entries_of(kept, kept->scales[index].address) == 1u);
        CHECK(index == 0u || kept->scales[index - 1u].rssi >= kept->scales[index].rssi);
    }
}

/**
 * A single scan: one list after its window, refused calls from the callback, and a new scan
 * started from the callback.
 *
 * @param seen The observations.
 */
static void test_single_scan(observed *const seen)
{
    printf("single scan\n");
    const acaia_linux_scan_options too_long = { ACAIA_LINUX_MAX_SCAN_DURATION_MS + 1u, false };
    const acaia_linux_scan_options options = { 1000u, false };
    const unsigned reads = counter("GetManagedObjects");
    const unsigned get_all = counter("GetAll");
    int timeout = -1;
    CHECK(acaia_linux_scan_start(seen->handle, &too_long) == ACAIA_LINUX_INVALID_ARGUMENT);
    CHECK(acaia_linux_scan_start(seen->handle, &options) == ACAIA_LINUX_OK);
    const acaia_time_ms start = acaia_linux_now();
    CHECK(acaia_linux_is_scanning(seen->handle));
    CHECK(acaia_linux_scan_start(seen->handle, NULL) == ACAIA_LINUX_SCAN_IN_PROGRESS);
    CHECK(acaia_linux_timeout_ms(seen->handle, &timeout) == ACAIA_LINUX_OK);
    CHECK(timeout >= 0 && timeout <= 1000);
    seen->probe = true;
    seen->restart = true;
    run_until(seen, 1u, 3000u);
    const acaia_time_ms elapsed = seen->results[0].at - start;
    printf("    list after %u ms of 1000\n", (unsigned)elapsed);
    CHECK(seen->result_count == 1u && elapsed >= 1000u && elapsed < 1300u);
    CHECK(seen->results[0].finished);
    check_full_list(&seen->results[0]);
    CHECK(counter("GetManagedObjects") == reads + 1u);
    CHECK(counter("GetAll") == get_all);
    for (unsigned index = 0; index < 4u; index++) {
        CHECK(seen->refused[index] == ACAIA_LINUX_BUSY);
    }
    CHECK(seen->restarted == ACAIA_LINUX_OK); /* A new scan, from the callback. */
    run_until(seen, 2u, 2000u);
    CHECK(seen->result_count == 2u && seen->results[1].finished);
    check_full_list(&seen->results[1]);
    CHECK(!acaia_linux_is_scanning(seen->handle));
}

/**
 * A cancelled scan reports nothing.
 *
 * @param seen The observations.
 */
static void test_cancel(observed *const seen)
{
    printf("cancel\n");
    const acaia_linux_scan_options options = { 300u, true };
    seen->result_count = 0u;
    CHECK(acaia_linux_scan_start(seen->handle, &options) == ACAIA_LINUX_OK);
    CHECK(acaia_linux_scan_stop(seen->handle) == ACAIA_LINUX_OK);
    CHECK(!acaia_linux_is_scanning(seen->handle));
    const acaia_time_ms end = acaia_linux_now() + 600u;
    while ((int32_t)(end - acaia_linux_now()) > 0) {
        CHECK(acaia_linux_wait(seen->handle, 50) == ACAIA_LINUX_OK);
    }
    CHECK(seen->result_count == 0u);
    CHECK(acaia_linux_scan_stop(seen->handle) == ACAIA_LINUX_OK);
}

/**
 * A continuous scan: a list per window, independent of the one before, until stopped from the
 * callback.
 *
 * @param seen The observations.
 */
static void test_continuous(observed *const seen)
{
    printf("continuous scan\n");
    const acaia_linux_scan_options options = { 400u, true };
    const unsigned starts = counter("StartDiscovery");
    seen->result_count = 0u;
    seen->stop_at = 3u;
    CHECK(acaia_linux_scan_start(seen->handle, &options) == ACAIA_LINUX_OK);
    run_until(seen, 1u, 2000u);
    CHECK(seen->result_count == 1u && !seen->results[0].finished);
    check_full_list(&seen->results[0]);
    CHECK(acaia_linux_is_scanning(seen->handle));
    /* The scale leaves; the window after the current one no longer lists it. */
    CHECK(call_mock("SetInRange", NULL, "sb", "AA:BB:CC:DD:EE:01", 0) >= 0);
    run_until(seen, 3u, 2000u);
    CHECK(seen->result_count == 3u);
    CHECK(!seen->results[2].finished && seen->results[2].error == ACAIA_LINUX_OK);
    CHECK(entries_of(&seen->results[2], "AA:BB:CC:DD:EE:01") == 0u);
    CHECK(entries_of(&seen->results[2], "AA:BB:CC:DD:EE:03") == 1u);
    const acaia_time_ms gap = seen->results[2].at - seen->results[1].at;
    printf("    windows %u ms apart, of 400\n", (unsigned)gap);
    CHECK(gap >= 400u && gap < 600u);
    CHECK(!acaia_linux_is_scanning(seen->handle)); /* Stopped from the third result. */
    run_until(seen, 4u, 700u);
    CHECK(seen->result_count == 3u);
    /* The start, and one restart after each window: the next window had begun when the third
     * result stopped the scan. */
    CHECK(counter("StartDiscovery") == starts + 4u);
    seen->stop_at = 0u;
    CHECK(call_mock("SetInRange", NULL, "sb", "AA:BB:CC:DD:EE:01", 1) >= 0);
}

/**
 * Bluetooth switched off during a continuous scan ends it with an error.
 *
 * @param seen The observations.
 */
static void test_powered_off(observed *const seen)
{
    printf("powered off\n");
    const acaia_linux_scan_options options = { 300u, true };
    seen->result_count = 0u;
    CHECK(acaia_linux_scan_start(seen->handle, &options) == ACAIA_LINUX_OK);
    CHECK(call_mock("SetPowered", NULL, "b", 0) >= 0);
    run_until(seen, 1u, 2000u);
    CHECK(seen->result_count == 1u);
    CHECK(seen->results[0].error == ACAIA_LINUX_BLUETOOTH_POWERED_OFF);
    CHECK(seen->results[0].finished && seen->results[0].count == 0u);
    CHECK(!acaia_linux_is_scanning(seen->handle));
    CHECK(acaia_linux_scan_start(seen->handle, &options) == ACAIA_LINUX_BLUETOOTH_POWERED_OFF);
    CHECK(!acaia_linux_is_scanning(seen->handle));
    CHECK(call_mock("SetPowered", NULL, "b", 1) >= 0);
}

/**
 * Connects to a scale that never completes a step, and checks the timeout and the cancellation.
 *
 * @param seen    The observations.
 * @param address The address of the scale.
 * @param timeout The timeout in milliseconds.
 */
static void check_connect_times_out(observed *const seen, const char *const address,
                                    const uint32_t timeout)
{
    char key[64];
    snprintf(key, sizeof(key), "Disconnect %s", address);
    const unsigned disconnects = counter(key);
    const acaia_time_ms start = acaia_linux_now();
    CHECK(acaia_linux_connect(seen->handle, address, timeout) == ACAIA_LINUX_TIMED_OUT);
    const acaia_time_ms elapsed = acaia_linux_now() - start;
    printf("    timed out after %u ms of %u\n", (unsigned)elapsed, (unsigned)timeout);
    CHECK(elapsed + 50u >= timeout);
    CHECK(elapsed <= timeout + 500u);
    CHECK(counter(key) == disconnects + 1u);
    CHECK(!acaia_linux_is_connected(seen->handle));
}

/**
 * Connects, receives notifications, writes, and disconnects.
 *
 * @param seen The observations.
 */
static void test_connect(observed *const seen)
{
    printf("connect\n");
    const acaia_linux_scan_options options = { 5000u, true };
    CHECK(acaia_linux_scan_start(seen->handle, &options) == ACAIA_LINUX_OK);
    CHECK(acaia_linux_connect(seen->handle, "AA:BB:CC:DD:EE:01", 5000u) == ACAIA_LINUX_OK);
    CHECK(!acaia_linux_is_scanning(seen->handle)); /* Connecting cancels the scan. */
    CHECK(acaia_linux_is_connected(seen->handle));
    const acaia_time_ms end = acaia_linux_now() + 500u;
    while ((int32_t)(end - acaia_linux_now()) > 0) {
        CHECK(acaia_linux_wait(seen->handle, 20) == ACAIA_LINUX_OK);
    }
    CHECK(seen->notifications >= 4u);
    CHECK(seen->close_in_notification == ACAIA_LINUX_BUSY);
    CHECK(seen->write_in_notification == ACAIA_LINUX_OK);
    CHECK(counter("WriteValue command") == 1u);
    CHECK(acaia_linux_disconnect(seen->handle) == ACAIA_LINUX_OK);
    CHECK(!acaia_linux_is_connected(seen->handle));
    CHECK(acaia_linux_disconnect(seen->handle) == ACAIA_LINUX_NOT_CONNECTED);
}

/**
 * Runs the tests.
 *
 * @return 0 when every check passed.
 */
int main(void)
{
    static observed seen;
    const acaia_linux_callbacks callbacks = { on_scan_result, on_notification, NULL, &seen };
    CHECK(acaia_linux_open(&callbacks, &seen.handle) == ACAIA_LINUX_OK);
    if (seen.handle == NULL) {
        printf("cannot open the transport: is the mock running?\n");
        return 1;
    }
    test_single_scan(&seen);
    test_cancel(&seen);
    test_continuous(&seen);
    test_powered_off(&seen);
    printf("connect timeouts\n");
    check_connect_times_out(&seen, "AA:BB:CC:DD:EE:02", 800u);
    check_connect_times_out(&seen, "AA:BB:CC:DD:EE:03", 1500u);
    CHECK(acaia_linux_connect(seen.handle, "AA:BB:CC:DD:EE:01", 0u) ==
          ACAIA_LINUX_INVALID_ARGUMENT);
    test_connect(&seen);
    CHECK(acaia_linux_close(seen.handle) == ACAIA_LINUX_OK);
    printf("%u checks, %u failed\n", checks, failures);
    return failures == 0u ? 0 : 1;
}
