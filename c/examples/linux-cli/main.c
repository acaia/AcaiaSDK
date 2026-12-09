/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file main.c
 * acaia-cli: scans for Acaia scales over BlueZ, lets the user choose one, connects, prints the
 * readings, and sends commands from the keyboard.
 *
 * Usage: acaia-cli [--scan-seconds N] [--watch] [address or name prefix]
 *
 * It scans for N seconds (5 by default) and lists the scales heard, strongest first. With an
 * address or a name prefix it connects to the first scale that matches; otherwise it asks which
 * one. With --watch it scans continuously and lists the scales again after each window, until a
 * scale is chosen.
 *
 * Keys: t tare, s start the timer, x stop the timer, r reset the timer, i request the status,
 * q quit. Ctrl-C also quits. Both disconnect cleanly.
 */

#define _POSIX_C_SOURCE 200809L

#include <errno.h>
#include <poll.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <strings.h>
#include <termios.h>
#include <unistd.h>

#include "acaia/acaia.h"
#include "acaia/linux.h"

/** The scan window when --scan-seconds is not given, in seconds. */
#define DEFAULT_SCAN_SECONDS 5u

/** The longest scan window --scan-seconds accepts, in seconds. */
#define MAX_SCAN_SECONDS (ACAIA_LINUX_MAX_SCAN_DURATION_MS / 1000u)

/** Set by the SIGINT and SIGTERM handler. */
static volatile sig_atomic_t interrupted;

/** The state of the program. */
typedef struct app {
    acaia_linux *bluetooth;          /**< The transport. */
    acaia_session session;           /**< The protocol state. */
    const char *filter;              /**< The address or name prefix to look for, or NULL. */
    acaia_linux_scan_options scan;   /**< How to scan. */
    acaia_linux_scale shown[ACAIA_LINUX_SCAN_MAX_SCALES]; /**< The scales of the last list. */
    size_t shown_count;              /**< The number of entries of `shown`. */
    bool scan_over;                  /**< The scan has ended, with a list or an error. */
    bool scan_failed;                /**< The scan ended with an error. */
    bool found;                      /**< Whether `scale` holds a scale to connect to. */
    acaia_linux_scale scale;         /**< The scale chosen. */
    bool lost;                       /**< The connection or the session was lost. */
    acaia_linux_error write_error;   /**< The first failed write, or ACAIA_LINUX_OK. */
    bool quit;                       /**< The user asked to quit. */
} app;

/** The terminal settings to restore at exit. */
static struct termios saved_terminal;

/** Whether `saved_terminal` holds settings to restore. */
static bool terminal_changed;

/**
 * Records a signal so that the main loop can disconnect and exit.
 *
 * @param signal_number The signal.
 */
static void on_signal(const int signal_number)
{
    (void)signal_number;
    interrupted = 1;
}

/**
 * Installs the handler for SIGINT and SIGTERM, without SA_RESTART so that poll returns.
 *
 * @return 0, or -1 when a handler could not be installed.
 */
static int install_signal_handlers(void)
{
    struct sigaction action;
    memset(&action, 0, sizeof(action));
    action.sa_handler = on_signal;
    if (sigemptyset(&action.sa_mask) != 0) {
        return -1;
    }
    return (sigaction(SIGINT, &action, NULL) != 0 || sigaction(SIGTERM, &action, NULL) != 0)
               ? -1
               : 0;
}

/**
 * Makes the terminal deliver each key at once, without echo. Ctrl-C still raises SIGINT.
 */
static void terminal_raw(void)
{
    struct termios raw;
    if (!isatty(STDIN_FILENO) || tcgetattr(STDIN_FILENO, &saved_terminal) != 0) {
        return; /* Not a terminal: keys arrive as lines, which also works. */
    }
    raw = saved_terminal;
    raw.c_lflag &= (tcflag_t) ~(ICANON | ECHO);
    raw.c_cc[VMIN] = 1;
    raw.c_cc[VTIME] = 0;
    terminal_changed = tcsetattr(STDIN_FILENO, TCSANOW, &raw) == 0;
}

/** Restores the terminal settings. */
static void terminal_restore(void)
{
    if (terminal_changed && tcsetattr(STDIN_FILENO, TCSANOW, &saved_terminal) != 0) {
        perror("tcsetattr");
    }
    terminal_changed = false;
}

/**
 * Whether a scale matches the address or name prefix given on the command line.
 *
 * @param self  The app.
 * @param scale The scale.
 * @return true when it matches, or when no filter was given.
 */
static bool matches_filter(const app *const self, const acaia_linux_scale *const scale)
{
    return self->filter == NULL || strcasecmp(self->filter, scale->address) == 0 ||
           strncasecmp(self->filter, scale->name, strlen(self->filter)) == 0;
}

/**
 * Keeps and prints the list of a scan window. Each list replaces the one before: the lists of
 * the windows are independent, and each scale is in a list once.
 *
 * @param self   The app.
 * @param result The list.
 */
static void show_list(app *const self, const acaia_linux_scan_result *const result)
{
    self->shown_count = 0u;
    for (size_t index = 0; index < result->count; index++) {
        if (matches_filter(self, &result->scales[index])) {
            self->shown[self->shown_count] = result->scales[index];
            self->shown_count++;
        }
    }
    printf("%zu scale%s found%s\n", self->shown_count, self->shown_count == 1u ? "" : "s",
           result->truncated ? " (more were heard than the list holds)" : "");
    for (size_t index = 0; index < self->shown_count; index++) {
        const acaia_linux_scale *const scale = &self->shown[index];
        printf("%2zu  %s  %-20s  %-12s  %d dBm\n", index + 1u, scale->address, scale->name,
               acaia_model_name(scale->model), (int)scale->rssi);
    }
}

/**
 * Receives the list of a scan window, or the error that ended the scan. With a filter, chooses
 * the first matching scale, which has the strongest signal.
 *
 * @param context The app.
 * @param result  The list. Valid only during the call: `show_list` copies it.
 */
static void on_scan_result(void *const context, const acaia_linux_scan_result *const result)
{
    app *const self = (app *)context;
    self->scan_over = result->finished;
    if (result->error != ACAIA_LINUX_OK) {
        fprintf(stderr, "scan: %s\n", acaia_linux_error_string(result->error));
        self->scan_failed = true;
        return;
    }
    show_list(self, result);
    if (self->filter != NULL && self->shown_count > 0u) {
        self->scale = self->shown[0];
        self->found = true;
    } else if (self->shown_count > 0u) {
        printf("choose a scale: its number and Enter%s\n",
               self->scan.continuous ? " (the list is updated while you wait)" : "");
    }
}

/**
 * Prints one event of the session.
 *
 * @param self  The app.
 * @param event The event.
 */
static void print_event(app *const self, const acaia_event *const event)
{
    static const char *const states[] = { "ready", "running", "stopped" };
    switch (event->kind) {
    case ACAIA_EVENT_READY:
        printf("connected. Keys: t tare, s start, x stop, r reset, i status, q quit\n");
        break;
    case ACAIA_EVENT_WEIGHT:
        printf("weight  %.*f %s%s\n", (int)event->weight.decimal_places,
               acaia_weight_value(&event->weight),
               event->weight.unit == ACAIA_UNIT_OUNCES ? "oz" : "g",
               event->weight.stable ? "" : "  (changing)");
        break;
    case ACAIA_EVENT_TIMER:
        printf("timer   %u:%02u.%u%s%s\n", (unsigned)event->timer.minutes,
               (unsigned)event->timer.seconds, (unsigned)event->timer.tenths,
               event->timer.has_state ? "  " : "",
               event->timer.has_state ? states[event->timer.state] : "");
        break;
    case ACAIA_EVENT_BATTERY:
        printf("battery %u %%\n", event->battery_percent > 100u ? 100u : event->battery_percent);
        break;
    case ACAIA_EVENT_STATUS:
        printf("status  battery %u %%, unit %s\n", (unsigned)event->status.battery_percent,
               !event->status.has_unit                   ? "not reported"
               : event->status.unit == ACAIA_UNIT_OUNCES ? "oz"
                                                         : "g");
        break;
    case ACAIA_EVENT_FRAME_REJECTED:
        fprintf(stderr, "rejected a frame\n");
        break;
    case ACAIA_EVENT_LOST:
    default:
        fprintf(stderr, "the scale stopped sending data\n");
        self->lost = true;
        break;
    }
}

/**
 * The effect callback of the session: writes commands and prints events.
 *
 * @param context The app.
 * @param effect  The effect.
 */
static void on_effect(void *const context, const acaia_effect *const effect)
{
    app *const self = (app *)context;
    if (effect->kind == ACAIA_EFFECT_EVENT) {
        print_event(self, &effect->event);
        return;
    }
    if (self->write_error != ACAIA_LINUX_OK) {
        return; /* The connection is ending: send nothing more. */
    }
    self->write_error =
        acaia_linux_write(self->bluetooth, effect->command.bytes, effect->command.length);
    if (self->write_error == ACAIA_LINUX_OK && effect->command.kind == ACAIA_COMMAND_TIMER &&
        acaia_session_timer_written(&self->session, acaia_linux_now()) != ACAIA_OK) {
        self->write_error = ACAIA_LINUX_SYSTEM_ERROR;
    }
}

/**
 * The sink of the session.
 *
 * @param self The app.
 * @return The sink.
 */
static acaia_effect_sink sink_of(app *const self)
{
    const acaia_effect_sink sink = { on_effect, self };
    return sink;
}

/**
 * Passes a notification to the session.
 *
 * @param context The app.
 * @param bytes   The value.
 * @param length  Its length.
 */
static void on_notification(void *const context, const uint8_t *const bytes, const size_t length)
{
    app *const self = (app *)context;
    const acaia_effect_sink sink = sink_of(self);
    const acaia_result result =
        acaia_session_receive(&self->session, bytes, length, acaia_linux_now(), &sink);
    if (result != ACAIA_OK) {
        fprintf(stderr, "receive: %s\n", acaia_result_string(result));
        self->lost = true;
    }
}

/**
 * Notes that the link dropped.
 *
 * @param context The app.
 */
static void on_connection_lost(void *const context)
{
    app *const self = (app *)context;
    fprintf(stderr, "the connection was lost\n");
    self->lost = true;
}

/**
 * Reads the user's choice of a scale: a number from the list and Enter.
 *
 * @param self The app.
 * @return 0, or -1 when standard input ended.
 */
static int read_choice(app *const self)
{
    char line[32];
    if (fgets(line, sizeof(line), stdin) == NULL) {
        return -1;
    }
    char *end = NULL;
    const unsigned long number = strtoul(line, &end, 10);
    if (end == line || number == 0u || number > self->shown_count) {
        printf("type a number from 1 to %zu\n", self->shown_count);
        return 0;
    }
    self->scale = self->shown[number - 1u];
    self->found = true;
    return 0;
}

/**
 * Whether the scan step is over: a scale was chosen, the scan ended without a choice to make,
 * or the user interrupted.
 *
 * @param self The app.
 * @return true when it is.
 */
static bool scan_step_over(const app *const self)
{
    return self->found || self->scan_failed || interrupted ||
           (self->scan_over && self->shown_count == 0u);
}

/**
 * Scans, lists the scales, and waits until one is chosen.
 *
 * @param self The app.
 * @return 0 when a scale was chosen.
 */
static int scan_for_scale(app *const self)
{
    const acaia_linux_error error = acaia_linux_scan_start(self->bluetooth, &self->scan);
    if (error != ACAIA_LINUX_OK) {
        fprintf(stderr, "scan: %s\n", acaia_linux_error_string(error));
        return -1;
    }
    printf("scanning for %u s%s ...\n", (unsigned)(self->scan.duration_ms / 1000u),
           self->scan.continuous ? " at a time" : "");
    bool input_open = true;
    while (!scan_step_over(self)) {
        int timeout = -1;
        struct pollfd fds[2] = {
            { acaia_linux_fd(self->bluetooth), acaia_linux_poll_events(self->bluetooth), 0 },
            { input_open && self->shown_count > 0u ? STDIN_FILENO : -1, POLLIN, 0 },
        };
        if (acaia_linux_timeout_ms(self->bluetooth, &timeout) != ACAIA_LINUX_OK ||
            (poll(fds, 2, timeout) < 0 && errno != EINTR) ||
            acaia_linux_process(self->bluetooth) != ACAIA_LINUX_OK) {
            fprintf(stderr, "scan: the event loop failed\n");
            return -1;
        }
        if ((fds[1].revents & (POLLIN | POLLHUP)) != 0 && read_choice(self) != 0) {
            input_open = false;
        }
    }
    /* Choosing a scale ends a continuous scan; connecting would cancel it anyway. */
    const acaia_linux_error stopped = acaia_linux_scan_stop(self->bluetooth);
    if (stopped != ACAIA_LINUX_OK) {
        fprintf(stderr, "scan: %s\n", acaia_linux_error_string(stopped));
    }
    if (!self->found && !self->scan_failed && !interrupted) {
        fprintf(stderr, "no scale %s\n", self->shown_count == 0u ? "found" : "chosen");
    }
    return self->found ? 0 : -1;
}

/**
 * Sends the command of a key.
 *
 * @param self The app.
 * @param key  The key.
 */
static void handle_key(app *const self, const char key)
{
    const acaia_effect_sink sink = sink_of(self);
    const acaia_time_ms now = acaia_linux_now();
    acaia_result result = ACAIA_OK;
    switch (key) {
    case 't':
        result = acaia_session_tare(&self->session, now, &sink);
        break;
    case 's':
        result = acaia_session_timer(&self->session, ACAIA_TIMER_START, now, &sink);
        break;
    case 'x':
        result = acaia_session_timer(&self->session, ACAIA_TIMER_STOP, now, &sink);
        break;
    case 'r':
        result = acaia_session_timer(&self->session, ACAIA_TIMER_RESET, now, &sink);
        break;
    case 'i':
        result = acaia_session_request_status(&self->session, now, &sink);
        break;
    case 'q':
        self->quit = true;
        break;
    default:
        break;
    }
    if (result != ACAIA_OK) {
        printf("not sent: %s\n", acaia_result_string(result));
    }
}

/**
 * The time to wait in poll: until the session's next deadline or the bus timeout.
 *
 * @param self The app.
 * @return The timeout in milliseconds, or -1 for none.
 */
static int poll_timeout(const app *const self)
{
    int timeout = -1;
    acaia_time_ms deadline = 0;
    if (acaia_linux_timeout_ms(self->bluetooth, &timeout) != ACAIA_LINUX_OK) {
        timeout = 100; /* Fall back to polling often. */
    }
    if (acaia_session_next_deadline(&self->session, &deadline)) {
        const int32_t left = (int32_t)(deadline - acaia_linux_now());
        const int session_timeout = left > 0 ? (int)left : 0;
        timeout = (timeout < 0 || session_timeout < timeout) ? session_timeout : timeout;
    }
    return timeout;
}

/**
 * Reads the keys that are waiting on standard input.
 *
 * @param self The app.
 * @return 0, or -1 when standard input ended.
 */
static int read_keys(app *const self)
{
    char keys[16];
    const ssize_t count = read(STDIN_FILENO, keys, sizeof(keys));
    if (count <= 0) {
        return (count == 0 || errno != EINTR) ? -1 : 0;
    }
    for (ssize_t index = 0; index < count; index++) {
        handle_key(self, keys[index]);
    }
    return 0;
}

/**
 * Runs the session until the user quits or the connection ends.
 *
 * @param self The app, connected.
 * @return 0 when the user quit, -1 when the connection ended or failed.
 */
static int run_session(app *const self)
{
    const acaia_effect_sink sink = sink_of(self);
    if (acaia_session_start(&self->session, acaia_linux_now(), &sink) != ACAIA_OK) {
        return -1;
    }
    bool input_open = true;
    while (!self->quit && !interrupted && !self->lost && self->write_error == ACAIA_LINUX_OK) {
        struct pollfd fds[2] = {
            { acaia_linux_fd(self->bluetooth), acaia_linux_poll_events(self->bluetooth), 0 },
            { input_open ? STDIN_FILENO : -1, POLLIN, 0 },
        };
        if (poll(fds, 2, poll_timeout(self)) < 0 && errno != EINTR) {
            perror("poll");
            return -1;
        }
        if ((fds[1].revents & (POLLIN | POLLHUP)) != 0 && read_keys(self) != 0) {
            input_open = false;
        }
        if (acaia_linux_process(self->bluetooth) != ACAIA_LINUX_OK ||
            (!self->lost &&
             acaia_session_advance(&self->session, acaia_linux_now(), &sink) != ACAIA_OK)) {
            return -1;
        }
    }
    if (self->write_error != ACAIA_LINUX_OK) {
        fprintf(stderr, "write: %s\n", acaia_linux_error_string(self->write_error));
    }
    return (self->quit || interrupted) ? 0 : -1;
}

/**
 * Connects to the scale found and runs the session, then disconnects.
 *
 * @param self The app, with a scale found.
 * @return 0 on a clean exit.
 */
static int connect_and_run(app *const self)
{
    printf("connecting to %s (%s) ...\n", self->scale.name, self->scale.address);
    acaia_linux_error error = acaia_linux_connect(self->bluetooth, self->scale.address,
                                                  ACAIA_LINUX_DEFAULT_CONNECT_TIMEOUT_MS);
    if (error != ACAIA_LINUX_OK) {
        fprintf(stderr, "connect: %s\n", acaia_linux_error_string(error));
        return -1;
    }
    if (acaia_session_init(&self->session, self->scale.model, self->scale.needs_heartbeat,
                           NULL) != ACAIA_OK) {
        return -1;
    }
    terminal_raw();
    const int status = run_session(self);
    terminal_restore();
    if (acaia_session_close(&self->session) != ACAIA_OK) {
        fprintf(stderr, "close: session busy\n");
    }
    if (acaia_linux_is_connected(self->bluetooth)) {
        error = acaia_linux_disconnect(self->bluetooth);
        printf("disconnected%s%s\n", error == ACAIA_LINUX_OK ? "" : ": ",
               error == ACAIA_LINUX_OK ? "" : acaia_linux_error_string(error));
    }
    return status;
}

/**
 * Reads the command line.
 *
 * @param self The app.
 * @param argc The number of arguments.
 * @param argv The arguments.
 * @return 0, or -1 for a malformed command line.
 */
static int parse_arguments(app *const self, const int argc, char **const argv)
{
    self->scan.duration_ms = DEFAULT_SCAN_SECONDS * 1000u;
    for (int index = 1; index < argc; index++) {
        if (strcmp(argv[index], "--watch") == 0) {
            self->scan.continuous = true;
        } else if (strcmp(argv[index], "--scan-seconds") == 0 && index + 1 < argc) {
            char *end = NULL;
            const unsigned long seconds = strtoul(argv[index + 1], &end, 10);
            if (*end != '\0' || seconds == 0u || seconds > MAX_SCAN_SECONDS) {
                return -1;
            }
            self->scan.duration_ms = (uint32_t)seconds * 1000u;
            index++;
        } else if (argv[index][0] != '-' && self->filter == NULL) {
            self->filter = argv[index];
        } else {
            return -1;
        }
    }
    return 0;
}

/**
 * Scans, connects to the chosen scale, and shows its readings.
 *
 * @param argc The number of arguments.
 * @param argv The arguments: see the usage at the top of this file.
 * @return 0 on a clean exit, 1 on failure.
 */
int main(const int argc, char **const argv)
{
    static app self;
    const acaia_linux_callbacks callbacks = { on_scan_result, on_notification,
                                              on_connection_lost, &self };
    if (parse_arguments(&self, argc, argv) != 0) {
        fprintf(stderr, "usage: %s [--scan-seconds N] [--watch] [address or name prefix]\n",
                argv[0]);
        return 2;
    }
    if (install_signal_handlers() != 0) {
        perror("sigaction");
        return 1;
    }
    printf("Acaia C SDK %s\n", ACAIA_VERSION_STRING);
    const acaia_linux_error error = acaia_linux_open(&callbacks, &self.bluetooth);
    if (error != ACAIA_LINUX_OK) {
        fprintf(stderr, "bluetooth: %s\n", acaia_linux_error_string(error));
        return 1;
    }
    int status = scan_for_scale(&self);
    if (status == 0) {
        status = connect_and_run(&self);
    }
    const acaia_linux_error closed = acaia_linux_close(self.bluetooth);
    if (closed != ACAIA_LINUX_OK) {
        fprintf(stderr, "close: %s\n", acaia_linux_error_string(closed));
    }
    return status == 0 ? 0 : 1;
}
