/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file porting.c
 * How to wire the Acaia core library into a Bluetooth stack of your own.
 *
 * The first part of this file is what a firmware port contains: functions that your stack's
 * events call (advertisement seen, services discovered, notification received, timer expired,
 * button pressed), and the effect callback that writes commands and handles events.
 *
 * The `port_` functions stand for the calls of your stack and your platform. Here they only print,
 * so that the file compiles and runs anywhere. Replace each one with the real call: for example
 * `ble_gattc_write_no_rsp_flat` on ESP-IDF NimBLE, `bt_gatt_write_without_response` on Zephyr, or
 * `sd_ble_gattc_write` on the nRF5 SDK.
 *
 * The second part, `main`, simulates a scale so that the skeleton can be run on a desktop.
 */

#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>

#include "acaia/acaia.h"

/* ------------------------------------------------------------------------------------------ */
/* Placeholders for your platform                                                             */
/* ------------------------------------------------------------------------------------------ */

/** The simulated millisecond clock. On a device, read a monotonic timer instead. */
static acaia_time_ms simulated_clock;

/**
 * Returns a monotonic time in milliseconds. Replace with your platform's clock, for example
 * `(acaia_time_ms)(esp_timer_get_time() / 1000)` or `k_uptime_get_32()`.
 *
 * @return The time.
 */
static acaia_time_ms port_now(void)
{
    return simulated_clock;
}

/**
 * Writes bytes to the write characteristic with Write Without Response. Replace with your stack.
 *
 * @param bytes  The frame.
 * @param length The number of bytes.
 * @return 0 on success, nonzero when the stack refused the write.
 */
static int port_ble_write(const uint8_t *const bytes, const size_t length)
{
    printf("  write %u bytes:", (unsigned)length);
    for (size_t index = 0; index < length; index++) {
        printf(" %02X", bytes[index]);
    }
    printf("\n");
    return 0;
}

/**
 * Arms a one-shot timer that calls `scale_on_timer` after `delay_ms`. Replace with your
 * platform's timer, for example `esp_timer_start_once` or `k_work_reschedule`.
 *
 * @param delay_ms The delay.
 */
static void port_timer_arm(const acaia_time_ms delay_ms)
{
    printf("  timer armed for %u ms\n", (unsigned)delay_ms);
}

/**
 * Disconnects the link. Replace with your stack.
 */
static void port_ble_disconnect(void)
{
    printf("  disconnect\n");
}

/* ------------------------------------------------------------------------------------------ */
/* The port: what your firmware contains                                                      */
/* ------------------------------------------------------------------------------------------ */

/** Everything the port keeps for one scale. One static instance; no allocation. */
typedef struct scale_port {
    acaia_session session;      /**< The protocol state. */
    acaia_model model;          /**< From the advertised name. */
    bool needs_heartbeat;       /**< From the advertised name. */
    bool write_failed;          /**< Set by the effect callback; handled after the call. */
    bool lost;                  /**< Set when the session reports `ACAIA_EVENT_LOST`. */
} scale_port;

/** The one scale this firmware talks to. */
static scale_port port;

/**
 * Shows an event. A machine would act on it: stop the grinder at the target weight, and so on.
 *
 * @param event The event.
 */
static void handle_event(const acaia_event *const event)
{
    switch (event->kind) {
    case ACAIA_EVENT_READY:
        printf("  ready\n");
        break;
    case ACAIA_EVENT_WEIGHT:
        printf("  weight %.*f %s%s\n", (int)event->weight.decimal_places,
               acaia_weight_value(&event->weight),
               event->weight.unit == ACAIA_UNIT_OUNCES ? "oz" : "g",
               event->weight.stable ? "" : " (changing)");
        break;
    case ACAIA_EVENT_TIMER:
        printf("  timer %u.%u s\n", (unsigned)(acaia_timer_elapsed_tenths(&event->timer) / 10u),
               (unsigned)(acaia_timer_elapsed_tenths(&event->timer) % 10u));
        break;
    case ACAIA_EVENT_BATTERY:
        printf("  battery %u %%\n", (unsigned)event->battery_percent);
        break;
    case ACAIA_EVENT_LOST:
        printf("  lost\n");
        port.lost = true;
        break;
    case ACAIA_EVENT_STATUS:
    case ACAIA_EVENT_FRAME_REJECTED:
    default:
        break;
    }
}

/**
 * The effect callback: writes commands and handles events. It must not call session functions,
 * except `acaia_session_timer_written` right after a timer command write.
 *
 * @param context The port.
 * @param effect  The effect.
 */
static void on_effect(void *const context, const acaia_effect *const effect)
{
    scale_port *const self = (scale_port *)context;
    if (effect->kind == ACAIA_EFFECT_EVENT) {
        handle_event(&effect->event);
        return;
    }
    if (self->write_failed || port_ble_write(effect->command.bytes, effect->command.length) != 0) {
        self->write_failed = true;
        return;
    }
    if (effect->command.kind == ACAIA_COMMAND_TIMER &&
        acaia_session_timer_written(&self->session, port_now()) != ACAIA_OK) {
        self->write_failed = true;
    }
}

/** The sink every session call uses. */
static const acaia_effect_sink sink = { on_effect, &port };

/**
 * Arms the timer for the session's next deadline, and ends the connection after a failure.
 * Call it after every session call.
 *
 * @param result The result of the session call.
 */
static void after_session_call(const acaia_result result)
{
    acaia_time_ms deadline = 0;
    if (result != ACAIA_OK || port.write_failed || port.lost) {
        printf("  ending: %s\n", acaia_result_string(result));
        if (acaia_session_close(&port.session) != ACAIA_OK) {
            printf("  close failed\n");
        }
        port_ble_disconnect();
        return;
    }
    if (acaia_session_next_deadline(&port.session, &deadline)) {
        /* A deadline that has passed already wraps to a huge difference: fire at once. */
        const acaia_time_ms delay = deadline - port_now();
        port_timer_arm(delay < 0x80000000u ? delay : 0u);
    }
}

/**
 * Your scan callback: keep a device whose name identifies a scale.
 *
 * @param name   The advertised local name bytes.
 * @param length Their number.
 * @return true when the device is a supported scale: connect to it.
 */
bool scale_on_advertisement(const char *const name, const size_t length)
{
    port.model = acaia_model_from_name(name, length);
    port.needs_heartbeat = acaia_name_needs_heartbeat(name, length);
    return port.model != ACAIA_MODEL_NONE;
}

/**
 * Your service discovery callback: choose the service by discovery, never by name. Call it with
 * the 128-bit UUID strings of the services the device offers. Then discover the characteristics
 * `service->notify` and `service->write` and enable notifications on the notify characteristic.
 *
 * @param offered The service UUIDs the device offers.
 * @param count   Their number.
 * @return The service to use, or NULL when the device offers none: disconnect.
 */
const acaia_gatt_service *scale_choose_service(const char *const *const offered,
                                               const size_t count)
{
    for (size_t index = 0; index < ACAIA_GATT_SERVICE_COUNT; index++) {
        const acaia_gatt_service *const service = acaia_gatt_service_at(index);
        for (size_t found = 0; found < count; found++) {
            if (acaia_gatt_service_find(offered[found]) == service) {
                return service;
            }
        }
    }
    return NULL;
}

/** Your callback for "notifications are enabled": the link is ready, start the session. */
void scale_on_link_ready(void)
{
    acaia_result result = acaia_session_init(&port.session, port.model, port.needs_heartbeat, NULL);
    port.write_failed = false;
    port.lost = false;
    if (result == ACAIA_OK) {
        result = acaia_session_start(&port.session, port_now(), &sink);
    }
    after_session_call(result);
}

/**
 * Your notification callback for the notify characteristic.
 *
 * @param bytes  The value.
 * @param length Its length.
 */
void scale_on_notification(const uint8_t *const bytes, const size_t length)
{
    after_session_call(acaia_session_receive(&port.session, bytes, length, port_now(), &sink));
}

/** Your timer callback: the deadline armed by `after_session_call` has come. */
void scale_on_timer(void)
{
    after_session_call(acaia_session_advance(&port.session, port_now(), &sink));
}

/**
 * Your button handler: tare, or start the timer.
 *
 * @param start_timer true to start the timer, false to tare.
 */
void scale_on_button(const bool start_timer)
{
    const acaia_result result =
        start_timer ? acaia_session_timer(&port.session, ACAIA_TIMER_START, port_now(), &sink)
                    : acaia_session_tare(&port.session, port_now(), &sink);
    if (result == ACAIA_ERR_NOT_CONNECTED || result == ACAIA_ERR_NO_TIMER) {
        printf("  command not sent: %s\n", acaia_result_string(result));
        return; /* Not a reason to end the connection. */
    }
    after_session_call(result);
}

/* ------------------------------------------------------------------------------------------ */
/* Simulation: drives the port as a Bluetooth stack and a scale would                         */
/* ------------------------------------------------------------------------------------------ */

/**
 * Runs the port against a simulated scale.
 *
 * @return 0 when the simulated connection became ready.
 */
int main(void)
{
    static const char name[] = "PEARLS-1A2B";
    static const char *const offered[] = { "0000180a-0000-1000-8000-00805f9b34fb",
                                           "49535343-fe7d-4ae5-8fa9-9fafd205e455" };
    /* An event message with a weight of 12.6 g, split over two notifications. */
    static const uint8_t part1[] = { 0xEF, 0xDD, 0x0C, 0x08, 0x05, 0x7E };
    static const uint8_t part2[] = { 0x00, 0x00, 0x00, 0x01, 0x00, 0x87, 0x05 };

    printf("advertisement \"%s\"\n", name);
    if (!scale_on_advertisement(name, strlen(name))) {
        return 1;
    }
    const acaia_gatt_service *const service = scale_choose_service(offered, 2u);
    if (service == NULL) {
        return 1;
    }
    printf("service %s, notify %s, write %s\n", service->service, service->notify, service->write);
    printf("link ready at 0 ms\n");
    scale_on_link_ready();
    simulated_clock = 150u;
    printf("timer at 150 ms\n");
    scale_on_timer();
    simulated_clock = 180u;
    printf("notifications at 180 ms\n");
    scale_on_notification(part1, sizeof(part1));
    scale_on_notification(part2, sizeof(part2));
    printf("buttons at 200 ms\n");
    simulated_clock = 200u;
    scale_on_button(false);
    scale_on_button(true);
    return acaia_session_is_ready(&port.session) ? 0 : 1;
}
