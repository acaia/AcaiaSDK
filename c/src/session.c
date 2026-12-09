/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file session.c
 * The protocol logic of one connection: the connection sequence (section 4), heartbeats,
 * liveness, the decoding of received frames into events, and the application's commands.
 */

#include "acaia/session.h"

#include <string.h>

#include "internal.h"

/** The stage of a session: created, and `acaia_session_start` has not been called. */
#define PHASE_IDLE 0u

/** The stage of a session: the connection sequence is running or complete. */
#define PHASE_ACTIVE 1u

/** The stage of a session: the session is over. */
#define PHASE_CLOSED 2u

/** The decimal places of a weight in grams on Cinco and Pyxis. */
#define STATUS_GRAMS_DECIMALS 2u

/** The decimal places of a weight in ounces on Cinco and Pyxis. */
#define STATUS_OUNCES_DECIMALS 4u

/** The largest timer action value. */
#define TIMER_ACTION_MAX 2u

/**
 * The value of `busy` while a call runs. A 32-bit pattern rather than a flag, so that
 * `acaia_session_init` can tell a running call from memory that was never initialised: the odds
 * that such memory holds this value are one in 2^32.
 */
#define BUSY_MARK 0x41434149u

/** Half the range of the time counter: a difference below it means "not earlier". */
#define HALF_RANGE 0x80000000u

/**
 * The spacing of timer commands as the millisecond clock shows it. The clock drops the fraction
 * of each time, so two times that it gives `ACAIA_TIMER_COMMAND_SPACING_MS` apart can be almost
 * one millisecond closer. One more millisecond on the clock means the spacing has passed.
 */
#define TIMER_SPACING_ON_CLOCK_MS (ACAIA_TIMER_COMMAND_SPACING_MS + 1u)

/** One call into the session: what the frame callback of the assembler needs. */
typedef struct call {
    /** The session. */
    acaia_session *session;

    /** Where effects go. */
    const acaia_effect_sink *sink;

    /** The current time. */
    acaia_time_ms now;
} call;

/**
 * Begins a call: checks the arguments and that no call is running, and marks the session busy.
 *
 * @param session The session.
 * @param sink    The effect sink, or NULL for a function that takes none.
 * @param needs_sink Whether the function takes a sink.
 * @return `ACAIA_OK`, `ACAIA_ERR_INVALID_ARGUMENT`, or `ACAIA_ERR_BUSY`.
 */
static acaia_result enter(acaia_session *const session, const acaia_effect_sink *const sink,
                          const bool needs_sink)
{
    if (session == NULL || (needs_sink && (sink == NULL || sink->emit == NULL))) {
        return ACAIA_ERR_INVALID_ARGUMENT;
    }
    if (session->busy == BUSY_MARK) {
        return ACAIA_ERR_BUSY;
    }
    session->busy = BUSY_MARK;
    return ACAIA_OK;
}

/**
 * Ends a call that `enter` began.
 *
 * @param session The session.
 * @param result  The result of the call.
 * @return `result`.
 */
static acaia_result leave(acaia_session *const session, const acaia_result result)
{
    session->busy = 0u;
    return result;
}

/**
 * Delivers a command to write.
 *
 * @param context The call.
 * @param command The command.
 */
static void emit_send(const call *const context, const acaia_command *const command)
{
    acaia_effect effect;
    memset(&effect, 0, sizeof(effect));
    effect.kind = ACAIA_EFFECT_SEND;
    effect.command = *command;
    context->sink->emit(context->sink->context, &effect);
}

/**
 * Delivers an event.
 *
 * @param context The call.
 * @param event   The event.
 */
static void emit_event(const call *const context, const acaia_event *const event)
{
    acaia_effect effect;
    memset(&effect, 0, sizeof(effect));
    effect.kind = ACAIA_EFFECT_EVENT;
    effect.event = *event;
    context->sink->emit(context->sink->context, &effect);
}

/**
 * Delivers an event that carries nothing but its kind.
 *
 * @param context The call.
 * @param kind    The kind.
 */
static void emit_simple(const call *const context, const acaia_event_kind kind)
{
    acaia_event event;
    memset(&event, 0, sizeof(event));
    event.kind = kind;
    emit_event(context, &event);
}

acaia_result acaia_session_init(acaia_session *const session, const acaia_model model,
                                const bool sends_heartbeat, const acaia_intervals *const intervals)
{
    static const acaia_intervals standard = ACAIA_INTERVALS_STANDARD;
    if (session == NULL || !acaia_model_is_supported(model)) {
        return ACAIA_ERR_INVALID_ARGUMENT;
    }
    if (session->busy == BUSY_MARK) {
        /* Called from the effect callback: resetting would pull the state from under the call. */
        return ACAIA_ERR_BUSY;
    }
    memset(session, 0, sizeof(*session));
    session->model = model;
    session->phase = PHASE_IDLE;
    session->timer_length = acaia_model_timer_length(model);
    session->status_unit_index = acaia_model_status_unit_index(model);
    session->has_timer = acaia_model_has_timer(model);
    session->decimals_from_status = acaia_model_decimals_from_status(model);
    session->sends_timer_messages = acaia_model_sends_timer_messages(model);
    session->sends_heartbeat = sends_heartbeat;
    session->status_unit = ACAIA_UNIT_GRAMS;
    const acaia_result result = acaia_command_notification_request(
        intervals != NULL ? intervals : &standard, &session->notification_request);
    if (result != ACAIA_OK) {
        return result;
    }
    return acaia_assembler_init(&session->assembler);
}

/**
 * Sends the identify command, and schedules the notification request and the next try.
 *
 * @param context The call.
 */
static void send_identify(const call *const context)
{
    acaia_session *const session = context->session;
    acaia_command command;
    if (acaia_command_identify(&command) != ACAIA_OK) {
        return; /* Cannot happen: the pointer is valid. */
    }
    session->notification_pending = true;
    session->identify_pending = true;
    session->identify_sent_at = context->now;
    emit_send(context, &command);
}

/**
 * Sends the heartbeat command and schedules the next one. A late heartbeat is not followed by
 * a burst: the next one is due one interval after this one.
 *
 * @param context The call.
 */
static void send_heartbeat(const call *const context)
{
    acaia_command command;
    if (acaia_command_heartbeat(&command) != ACAIA_OK) {
        return; /* Cannot happen: the pointer is valid. */
    }
    context->session->heartbeat_sent_at = context->now;
    emit_send(context, &command);
}

acaia_result acaia_session_start(acaia_session *const session, const acaia_time_ms now,
                                 const acaia_effect_sink *const effects)
{
    const acaia_result entered = enter(session, effects, true);
    if (entered != ACAIA_OK) {
        return entered;
    }
    if (session->phase != PHASE_IDLE) {
        return leave(session, ACAIA_ERR_INVALID_STATE);
    }
    const call context = { session, effects, now };
    session->phase = PHASE_ACTIVE;
    session->latest_time = now;
    session->last_frame_time = now;
    if (session->sends_heartbeat) {
        send_heartbeat(&context);
    }
    send_identify(&context);
    return leave(session, ACAIA_OK);
}

/**
 * Reports `ACAIA_EVENT_READY` once: when the notification request has been sent and a valid
 * frame has arrived.
 *
 * @param context The call.
 */
static void ready_if_due(const call *const context)
{
    acaia_session *const session = context->session;
    if (session->ready || session->notification_pending || !session->has_seen_frame) {
        return;
    }
    session->ready = true;
    emit_simple(context, ACAIA_EVENT_READY);
}

/**
 * Whether two timer readings are equal, including their state.
 *
 * @param a A reading.
 * @param b Another reading.
 * @return true when they are equal.
 */
static bool timer_equal(const acaia_timer *const a, const acaia_timer *const b)
{
    return a->minutes == b->minutes && a->seconds == b->seconds && a->tenths == b->tenths &&
           a->has_state == b->has_state && (!a->has_state || a->state == b->state);
}

/**
 * Reports the timer as zero after a reset, for as long as the scale repeats the same item with
 * zero minutes and zero seconds. On some models the tenths of that item are not zero: Pearl
 * sends `00 00 02` after every reset, which would read 0.2 seconds.
 *
 * @param session The session.
 * @param reading The reading from the timer item.
 * @return The reading to report.
 */
static acaia_timer without_reset_residue(acaia_session *const session, const acaia_timer reading)
{
    if (session->awaits_reset_reading && reading.minutes == 0u && reading.seconds == 0u) {
        session->awaits_reset_reading = false;
        session->has_reset_residue = true;
        session->reset_residue = reading;
    }
    if (!session->has_reset_residue || !timer_equal(&reading, &session->reset_residue)) {
        /* The command has not taken effect yet, or the timer is counting again. */
        session->has_reset_residue = false;
        return reading;
    }
    acaia_timer zero = reading;
    zero.tenths = 0u;
    return zero;
}

/**
 * Reports a timer item. A timer item without a state byte takes the state of the last timer
 * message, on a model that sends them.
 *
 * @param context The call.
 * @param item    The reading from the item.
 */
static void report_timer_item(const call *const context, const acaia_timer item)
{
    acaia_session *const session = context->session;
    acaia_event event;
    memset(&event, 0, sizeof(event));
    event.kind = ACAIA_EVENT_TIMER;
    event.timer = without_reset_residue(session, item);
    if (session->sends_timer_messages && !event.timer.has_state) {
        event.timer.has_state = session->has_timer_state;
        event.timer.state = session->has_timer_state ? session->timer_state : ACAIA_TIMER_STATE_READY;
    }
    session->last_timer = event.timer;
    session->has_last_timer = true;
    emit_event(context, &event);
}

/**
 * Reports one item of an event message. On Cinco and Pyxis, the weight takes its decimal
 * places from the unit of the last status message.
 *
 * @param context The call.
 * @param item    The item.
 */
static void report_item(const call *const context, const acaia_item *const item)
{
    const acaia_session *const session = context->session;
    acaia_event event;
    memset(&event, 0, sizeof(event));
    switch (item->kind) {
    case ACAIA_ITEM_WEIGHT:
        event.kind = ACAIA_EVENT_WEIGHT;
        event.weight = item->weight;
        if (session->decimals_from_status) {
            const bool ounces = session->status_unit == ACAIA_UNIT_OUNCES;
            event.weight.decimal_places = ounces ? STATUS_OUNCES_DECIMALS : STATUS_GRAMS_DECIMALS;
            event.weight.unit = session->status_unit;
        }
        emit_event(context, &event);
        break;
    case ACAIA_ITEM_TIMER:
        report_timer_item(context, item->timer);
        break;
    case ACAIA_ITEM_BATTERY:
    default:
        event.kind = ACAIA_EVENT_BATTERY;
        event.battery_percent = item->battery_percent;
        emit_event(context, &event);
        break;
    }
}

/**
 * Reports the items of an event message.
 *
 * @param context The call.
 * @param frame   The frame.
 */
static void handle_event_message(const call *const context, const acaia_frame *const frame)
{
    acaia_item_reader reader;
    if (acaia_item_reader_init(&reader, frame->payload, frame->payload_length,
                               context->session->timer_length) != ACAIA_OK) {
        return; /* Cannot happen: the payload and the timer length are valid. */
    }
    acaia_item item;
    while (acaia_item_reader_next(&reader, &item)) {
        report_item(context, &item);
    }
}

/**
 * Applies a timer message: the scale tells that its timer started, stopped, or was reset on
 * the scale itself. Reports the last timer reading with its new state. See section 6.8.
 *
 * @param context The call.
 * @param frame   The frame. Its payload has two bytes: one to ignore, then the action.
 */
static void handle_timer_message(const call *const context, const acaia_frame *const frame)
{
    acaia_session *const session = context->session;
    const uint8_t action = frame->payload[frame->payload_length - 1u];
    if (!session->sends_timer_messages || action > TIMER_ACTION_MAX) {
        return;
    }
    static const acaia_timer_state states[] = { ACAIA_TIMER_STATE_RUNNING,
                                                ACAIA_TIMER_STATE_READY,
                                                ACAIA_TIMER_STATE_STOPPED };
    session->has_timer_state = true;
    session->timer_state = states[action];
    if (action == ACAIA_TIMER_RESET) {
        memset(&session->last_timer, 0, sizeof(session->last_timer));
        session->has_last_timer = true;
    }
    if (!session->has_last_timer) {
        return;
    }
    session->last_timer.has_state = true;
    session->last_timer.state = session->timer_state;
    acaia_event event;
    memset(&event, 0, sizeof(event));
    event.kind = ACAIA_EVENT_TIMER;
    event.timer = session->last_timer;
    emit_event(context, &event);
}

/**
 * Reports a status message as a battery event and a status event, and keeps its unit.
 *
 * @param context The call.
 * @param frame   The frame.
 */
static void handle_status_message(const call *const context, const acaia_frame *const frame)
{
    acaia_session *const session = context->session;
    acaia_event event;
    memset(&event, 0, sizeof(event));
    if (!acaia_status_parse(frame->payload, frame->payload_length, session->status_unit_index,
                            &event.status)) {
        return;
    }
    if (event.status.has_unit) {
        session->status_unit = event.status.unit;
    }
    event.kind = ACAIA_EVENT_BATTERY;
    event.battery_percent = event.status.battery_percent;
    emit_event(context, &event);
    event.kind = ACAIA_EVENT_STATUS;
    emit_event(context, &event);
}

/**
 * Handles one output of the frame assembler.
 *
 * @param opaque The call.
 * @param frame  The frame or rejection.
 */
static void on_frame(void *const opaque, const acaia_frame *const frame)
{
    const call *const context = (const call *)opaque;
    acaia_session *const session = context->session;
    if (!frame->valid) {
        acaia_event event;
        memset(&event, 0, sizeof(event));
        event.kind = ACAIA_EVENT_FRAME_REJECTED;
        event.frame_error = frame->error;
        emit_event(context, &event);
        return;
    }
    session->last_frame_time = context->now;
    session->has_seen_frame = true;
    session->identify_pending = false; /* The scale has taken the identify command. */
    ready_if_due(context);
    switch (frame->type) {
    case ACAIA_TYPE_EVENT:
        handle_event_message(context, frame);
        break;
    case ACAIA_TYPE_TIMER:
        handle_timer_message(context, frame);
        break;
    case ACAIA_TYPE_STATUS:
        handle_status_message(context, frame);
        break;
    default:
        break;
    }
}

acaia_result acaia_session_receive(acaia_session *const session, const uint8_t *const bytes,
                                   const size_t length, const acaia_time_ms now,
                                   const acaia_effect_sink *const effects)
{
    if (bytes == NULL && length > 0u) {
        return ACAIA_ERR_INVALID_ARGUMENT;
    }
    const acaia_result entered = enter(session, effects, true);
    if (entered != ACAIA_OK) {
        return entered;
    }
    if (session->phase != PHASE_ACTIVE) {
        return leave(session, ACAIA_ERR_INVALID_STATE);
    }
    call context = { session, effects, now };
    session->latest_time = now;
    return leave(session,
                 acaia_assembler_feed(&session->assembler, bytes, length, on_frame, &context));
}

/**
 * Whether `interval` has passed since `since`. Correct across the wrap of the 32-bit counter for
 * up to 2^32 - 1 ms, given that `now` is not before `since`.
 *
 * @param now      The current time.
 * @param since    An earlier time.
 * @param interval The interval.
 * @return true when `now` is `interval` or more after `since`.
 */
static bool has_passed(const acaia_time_ms now, const acaia_time_ms since,
                       const acaia_time_ms interval)
{
    return (acaia_time_ms)(now - since) >= interval;
}

/**
 * The time left of `interval` after `since`, seen from `now`.
 *
 * @param now      The current time.
 * @param since    An earlier time.
 * @param interval The interval.
 * @return The time left, or 0 when the interval has passed.
 */
static acaia_time_ms time_left(const acaia_time_ms now, const acaia_time_ms since,
                               const acaia_time_ms interval)
{
    const acaia_time_ms elapsed = (acaia_time_ms)(now - since);
    return elapsed >= interval ? 0u : interval - elapsed;
}

/**
 * Brings the tracking of timer command writes up to date: a write that was not reported within
 * `ACAIA_TIMER_WRITE_TIMEOUT_MS` counts as finished at that timeout, and the spacing after a
 * finished write ends once it has passed. Clearing the finished write, rather than keeping its
 * time, means that no stored time is compared with a much later one.
 *
 * @param session The session.
 * @param now     The current time.
 */
static void settle_timer_write(acaia_session *const session, const acaia_time_ms now)
{
    if (session->timer_in_flight &&
        has_passed(now, session->timer_sent_at, ACAIA_TIMER_WRITE_TIMEOUT_MS)) {
        session->timer_in_flight = false;
        session->has_timer_written = true;
        session->timer_written_at = session->timer_sent_at + ACAIA_TIMER_WRITE_TIMEOUT_MS;
    }
    if (session->has_timer_written &&
        has_passed(now, session->timer_written_at, TIMER_SPACING_ON_CLOCK_MS)) {
        session->has_timer_written = false;
    }
}

/**
 * Sends the next queued timer command when no timer write is outstanding and the spacing since
 * the end of the previous one has passed.
 *
 * @param context The call.
 */
static void send_queued_timer(const call *const context)
{
    acaia_session *const session = context->session;
    settle_timer_write(session, context->now);
    if (session->queue_count == 0u || session->timer_in_flight || session->has_timer_written) {
        return;
    }
    acaia_command command;
    if (acaia_command_timer((acaia_timer_action)session->queue[0][0], session->queue[0][1],
                            &command) != ACAIA_OK) {
        return; /* Cannot happen: only valid actions are queued. */
    }
    session->queue_count--;
    memmove(session->queue[0], session->queue[1], (size_t)session->queue_count * 2u);
    session->timer_in_flight = true;
    session->timer_sent_at = context->now;
    emit_send(context, &command);
}

/**
 * Does the scheduled work that is due: the identify retry, the notification request, the
 * heartbeat, and a queued timer command.
 *
 * @param context The call.
 */
static void run_due_work(const call *const context)
{
    acaia_session *const session = context->session;
    if (session->identify_pending &&
        has_passed(context->now, session->identify_sent_at, ACAIA_IDENTIFY_RETRY_INTERVAL_MS)) {
        /* A scale that was not ready for the first identify command would stay silent. */
        send_identify(context);
    }
    if (session->notification_pending &&
        has_passed(context->now, session->identify_sent_at,
                   ACAIA_NOTIFICATION_REQUEST_DELAY_MS)) {
        session->notification_pending = false;
        emit_send(context, &session->notification_request);
    }
    if (session->sends_heartbeat &&
        has_passed(context->now, session->heartbeat_sent_at, ACAIA_HEARTBEAT_INTERVAL_MS)) {
        send_heartbeat(context);
    }
    send_queued_timer(context);
}

acaia_result acaia_session_advance(acaia_session *const session, const acaia_time_ms now,
                                   const acaia_effect_sink *const effects)
{
    const acaia_result entered = enter(session, effects, true);
    if (entered != ACAIA_OK) {
        return entered;
    }
    if (session->phase != PHASE_ACTIVE) {
        return leave(session, ACAIA_ERR_INVALID_STATE);
    }
    const call context = { session, effects, now };
    session->latest_time = now;
    if (has_passed(now, session->last_frame_time, ACAIA_LIVENESS_TIMEOUT_MS)) {
        session->phase = PHASE_CLOSED;
        session->queue_count = 0u;
        emit_simple(&context, ACAIA_EVENT_LOST);
        return leave(session, ACAIA_OK);
    }
    run_due_work(&context);
    ready_if_due(&context);
    return leave(session, ACAIA_OK);
}

/**
 * The time left until the next timer command work: the timeout of an unreported write, or the
 * end of the spacing before a queued command.
 *
 * @param session The session.
 * @param left    The time left so far.
 * @return The smaller of `left` and the time left for timer work.
 */
static acaia_time_ms timer_time_left(const acaia_session *const session, const acaia_time_ms left)
{
    const acaia_time_ms now = session->latest_time;
    acaia_time_ms timer_left = left;
    if (session->timer_in_flight) {
        timer_left = time_left(now, session->timer_sent_at, ACAIA_TIMER_WRITE_TIMEOUT_MS);
    } else if (session->queue_count > 0u && session->has_timer_written) {
        timer_left = time_left(now, session->timer_written_at, TIMER_SPACING_ON_CLOCK_MS);
    }
    return timer_left < left ? timer_left : left;
}

bool acaia_session_next_deadline(const acaia_session *const session,
                                 acaia_time_ms *const deadline)
{
    if (session == NULL || deadline == NULL || session->phase != PHASE_ACTIVE) {
        return false;
    }
    /* Every wait is measured from the latest time the session was given, so that no two stored
     * times are compared with each other. */
    const acaia_time_ms now = session->latest_time;
    acaia_time_ms left = time_left(now, session->last_frame_time, ACAIA_LIVENESS_TIMEOUT_MS);
    if (session->notification_pending) {
        const acaia_time_ms request = time_left(now, session->identify_sent_at,
                                                ACAIA_NOTIFICATION_REQUEST_DELAY_MS);
        left = request < left ? request : left;
    }
    if (session->identify_pending) {
        const acaia_time_ms retry = time_left(now, session->identify_sent_at,
                                              ACAIA_IDENTIFY_RETRY_INTERVAL_MS);
        left = retry < left ? retry : left;
    }
    if (session->sends_heartbeat) {
        const acaia_time_ms beat = time_left(now, session->heartbeat_sent_at,
                                             ACAIA_HEARTBEAT_INTERVAL_MS);
        left = beat < left ? beat : left;
    }
    *deadline = now + timer_time_left(session, left);
    return true;
}

/**
 * Begins an application command: checks the arguments and that the scale is connected.
 *
 * @param session The session.
 * @param effects The effect sink.
 * @return `ACAIA_OK` with the session marked busy, or the error (the session is left as it was).
 */
static acaia_result enter_command(acaia_session *const session,
                                  const acaia_effect_sink *const effects)
{
    const acaia_result entered = enter(session, effects, true);
    if (entered != ACAIA_OK) {
        return entered;
    }
    if (session->phase != PHASE_ACTIVE || !session->ready) {
        return leave(session, ACAIA_ERR_NOT_CONNECTED);
    }
    return ACAIA_OK;
}

/**
 * Sends a command that needs no session state: tare, status request, or notification request.
 *
 * @param session The session.
 * @param command The command, or NULL when building it failed.
 * @param built   The result of building it.
 * @param now     The current time.
 * @param effects The effect sink.
 * @return The result of the command.
 */
static acaia_result send_plain(acaia_session *const session, const acaia_command *const command,
                               const acaia_result built, const acaia_time_ms now,
                               const acaia_effect_sink *const effects)
{
    if (built != ACAIA_OK) {
        return built;
    }
    const acaia_result entered = enter_command(session, effects);
    if (entered != ACAIA_OK) {
        return entered;
    }
    const call context = { session, effects, now };
    session->latest_time = now;
    emit_send(&context, command);
    return leave(session, ACAIA_OK);
}

acaia_result acaia_session_tare(acaia_session *const session, const acaia_time_ms now,
                                const acaia_effect_sink *const effects)
{
    acaia_command command;
    const acaia_result built = acaia_command_tare(&command);
    return send_plain(session, &command, built, now, effects);
}

acaia_result acaia_session_request_status(acaia_session *const session, const acaia_time_ms now,
                                          const acaia_effect_sink *const effects)
{
    acaia_command command;
    const acaia_result built = acaia_command_status_request(&command);
    return send_plain(session, &command, built, now, effects);
}

acaia_result acaia_session_set_intervals(acaia_session *const session,
                                         const acaia_intervals *const intervals,
                                         const acaia_time_ms now,
                                         const acaia_effect_sink *const effects)
{
    acaia_command command;
    const acaia_result built = acaia_command_notification_request(intervals, &command);
    return send_plain(session, &command, built, now, effects);
}

acaia_result acaia_session_timer(acaia_session *const session, const acaia_timer_action action,
                                 const acaia_time_ms now, const acaia_effect_sink *const effects)
{
    if ((unsigned)action > TIMER_ACTION_MAX) {
        return ACAIA_ERR_INVALID_ARGUMENT;
    }
    const acaia_result entered = enter_command(session, effects);
    if (entered != ACAIA_OK) {
        return entered;
    }
    if (!session->has_timer) {
        return leave(session, ACAIA_ERR_NO_TIMER);
    }
    if (session->queue_count >= ACAIA_TIMER_QUEUE_CAPACITY) {
        return leave(session, ACAIA_ERR_QUEUE_FULL);
    }
    session->queue[session->queue_count][0] = (uint8_t)action;
    session->queue[session->queue_count][1] = session->timer_counter;
    session->queue_count++;
    session->timer_counter = (uint8_t)(session->timer_counter + 1u);
    /* The scale reports only changes made on the scale itself, so its state is now unknown. */
    session->has_timer_state = false;
    session->awaits_reset_reading = session->awaits_reset_reading || action == ACAIA_TIMER_RESET;
    const call context = { session, effects, now };
    session->latest_time = now;
    send_queued_timer(&context);
    return leave(session, ACAIA_OK);
}

acaia_result acaia_session_timer_written(acaia_session *const session, const acaia_time_ms now)
{
    /*
     * No busy check: this is the one call allowed from inside the effect callback. It touches
     * only the write tracking, which the session sets before it emits the timer command.
     */
    if (session == NULL) {
        return ACAIA_ERR_INVALID_ARGUMENT;
    }
    if (!session->timer_in_flight) {
        return ACAIA_ERR_INVALID_STATE;
    }
    session->timer_in_flight = false;
    session->has_timer_written = true;
    session->timer_written_at = now;
    if ((acaia_time_ms)(now - session->latest_time) < HALF_RANGE) {
        /* A write can be reported late, with the time it ended: the reference only moves on. */
        session->latest_time = now;
    }
    return ACAIA_OK;
}

acaia_result acaia_session_close(acaia_session *const session)
{
    const acaia_result entered = enter(session, NULL, false);
    if (entered != ACAIA_OK) {
        return entered;
    }
    session->phase = PHASE_CLOSED;
    session->queue_count = 0u;
    return leave(session, ACAIA_OK);
}

bool acaia_session_is_ready(const acaia_session *const session)
{
    return session != NULL && session->phase == PHASE_ACTIVE && session->ready;
}
