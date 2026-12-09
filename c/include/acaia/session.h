/*
 * Copyright 2026 Acaia Corp.
 * SPDX-License-Identifier: Apache-2.0
 */

/**
 * @file session.h
 * The protocol logic of one connection, without any input or output of its own.
 *
 * The owner tells the session what happened and when: the link opened
 * (`acaia_session_start`), bytes arrived (`acaia_session_receive`), time passed
 * (`acaia_session_advance`), or the application wants a command sent (`acaia_session_tare` and
 * the others). Each call passes the current time and an effect sink. The session answers through
 * the sink with effects: a command to write to the scale, or an event to report.
 *
 * The session does not read a clock, allocate memory, or call Bluetooth. Time is a parameter, so
 * tests run the whole connection sequence without waiting.
 *
 * ## Effects
 *
 * Effects arrive through a callback, `acaia_effect_sink::emit`, synchronously and in order,
 * before the call that produced them returns. A callback was chosen over a caller-provided array
 * because one notification can complete any number of frames: a callback has no capacity to
 * overflow and needs no copy.
 *
 * - `ACAIA_EFFECT_SEND`: write `effect->command.bytes` (`effect->command.length` bytes) to the
 *   write characteristic, with Write Without Response, in the order the effects arrive. When
 *   `effect->command.kind` is `ACAIA_COMMAND_TIMER`, call `acaia_session_timer_written` once
 *   the write has finished.
 * - `ACAIA_EFFECT_EVENT`: report `effect->event` to the application.
 *
 * The callback must not call a function of the same session, with one exception: it may call
 * `acaia_session_timer_written` right after writing a timer command. Any other call returns
 * `ACAIA_ERR_BUSY`. Note what to do, and do it after the call returns.
 *
 * ## Timer command spacing
 *
 * A scale can miss a timer command that directly follows another one, so the session keeps at
 * least `ACAIA_TIMER_COMMAND_SPACING_MS` between two timer commands, counted from the end of the
 * previous write. It queues timer commands: `acaia_session_timer` sends at once when it can, and
 * otherwise a later `acaia_session_advance` sends the command when it is due. The end of a write
 * is the time the owner passes to `acaia_session_timer_written`. Until that call, later timer
 * commands wait, but for at most `ACAIA_TIMER_WRITE_TIMEOUT_MS` after the send effect: then the
 * write counts as finished at that timeout, and the queue moves on. `acaia_session_next_deadline`
 * includes both the timeout and the end of the spacing.
 *
 * A millisecond clock drops the fraction of each time, so two times that it gives
 * `ACAIA_TIMER_COMMAND_SPACING_MS` apart can be almost one millisecond closer. The session
 * therefore sends the next timer command one millisecond later on the clock.
 *
 * ## Time
 *
 * Pass times from one monotonic millisecond clock, and never a time earlier than one already
 * given to the same session. The session measures every wait as the time elapsed since a stored
 * time, in unsigned 32-bit arithmetic. The counter can wrap around, a connection can last any
 * length of time, and waits stay correct for gaps between calls of up to 2^32 - 1 ms (about
 * 49.7 days).
 *
 * ## Order of events
 *
 * Within one `acaia_session_receive` call, `ACAIA_EVENT_READY` is reported at the first valid
 * frame. When a broken frame comes before it in the same notification, its
 * `ACAIA_EVENT_FRAME_REJECTED` is reported before `ACAIA_EVENT_READY`. This is the one place
 * where the order of events differs from the Swift SDK, which reports READY first.
 */

#ifndef ACAIA_SESSION_H
#define ACAIA_SESSION_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "acaia/common.h"
#include "acaia/model.h"
#include "acaia/protocol.h"

#ifdef __cplusplus
extern "C" {
#endif

/** The time between two heartbeat commands. */
#define ACAIA_HEARTBEAT_INTERVAL_MS 2000u

/** The time between the identify command and the notification request. */
#define ACAIA_NOTIFICATION_REQUEST_DELAY_MS 150u

/** The time after an identify command at which it is sent again when no frame has arrived. */
#define ACAIA_IDENTIFY_RETRY_INTERVAL_MS 1000u

/** The time without a valid frame after which the connection counts as lost. */
#define ACAIA_LIVENESS_TIMEOUT_MS 5000u

/** The shortest time between the end of one timer command write and the next timer command. */
#define ACAIA_TIMER_COMMAND_SPACING_MS 250u

/**
 * The time after the send effect of a timer command at which its write counts as finished when
 * the owner has not called `acaia_session_timer_written`. A safety net: a forgotten report
 * slows timer commands down but does not stop them.
 */
#define ACAIA_TIMER_WRITE_TIMEOUT_MS 1000u

/** The number of timer commands the session queues while it waits to send them. */
#define ACAIA_TIMER_QUEUE_CAPACITY 4

/** What an event reports. */
typedef enum acaia_event_kind {
    /** The connection sequence is complete and the scale is sending data. Reported once. */
    ACAIA_EVENT_READY = 0,

    /** The scale reported a weight: `event.weight`. */
    ACAIA_EVENT_WEIGHT = 1,

    /** The scale reported its timer: `event.timer`. */
    ACAIA_EVENT_TIMER = 2,

    /**
     * The scale reported its battery level: `event.battery_percent`. It comes from battery
     * items and from status messages, so the same level can repeat. Some firmware reports more
     * than 100: show it as 100.
     */
    ACAIA_EVENT_BATTERY = 3,

    /** The scale sent a status message: `event.status`. A battery event precedes it. */
    ACAIA_EVENT_STATUS = 4,

    /** A candidate frame was rejected: `event.frame_error`. For diagnostics only. */
    ACAIA_EVENT_FRAME_REJECTED = 5,

    /**
     * No valid frame arrived for `ACAIA_LIVENESS_TIMEOUT_MS`. The session is over: disconnect.
     */
    ACAIA_EVENT_LOST = 6
} acaia_event_kind;

/** Something the session reports. Only the field that `kind` names is meaningful. */
typedef struct acaia_event {
    /** What the event reports. */
    acaia_event_kind kind;

    /** For `ACAIA_EVENT_WEIGHT`. */
    acaia_weight weight;

    /** For `ACAIA_EVENT_TIMER`. */
    acaia_timer timer;

    /** For `ACAIA_EVENT_BATTERY`. */
    uint8_t battery_percent;

    /** For `ACAIA_EVENT_STATUS`. */
    acaia_status status;

    /** For `ACAIA_EVENT_FRAME_REJECTED`. */
    acaia_frame_error frame_error;
} acaia_event;

/** The kind of an effect. */
typedef enum acaia_effect_kind {
    /** Write `effect.command` to the scale. */
    ACAIA_EFFECT_SEND = 0,

    /** Report `effect.event` to the application. */
    ACAIA_EFFECT_EVENT = 1
} acaia_effect_kind;

/** Something the owner of a session must do. Only the field that `kind` names is meaningful. */
typedef struct acaia_effect {
    /** What to do. */
    acaia_effect_kind kind;

    /** For `ACAIA_EFFECT_SEND`: the frame to write. */
    acaia_command command;

    /** For `ACAIA_EFFECT_EVENT`: the event to report. */
    acaia_event event;
} acaia_effect;

/**
 * Receives one effect.
 *
 * @param context The `context` of the sink.
 * @param effect  The effect. Valid only during the call: copy what you keep.
 */
typedef void (*acaia_effect_fn)(void *context, const acaia_effect *effect);

/** Where a session delivers its effects. */
typedef struct acaia_effect_sink {
    /** Called once for each effect, in order. Must not be NULL. */
    acaia_effect_fn emit;

    /** Passed to `emit`. */
    void *context;
} acaia_effect_sink;

/**
 * The state of one connection. Allocate it anywhere (static, stack, or inside your own struct)
 * and initialise it with `acaia_session_init`. All fields are private: they are in the header
 * only so that the caller can allocate the struct. It takes 392 bytes on a 64-bit target such as
 * x86-64 or AArch64 Linux, and a little less on a 32-bit microcontroller, where `size_t` has 4
 * bytes. `sizeof(acaia_session)` gives the exact figure.
 */
typedef struct acaia_session {
    acaia_assembler assembler;              /**< Finds frames in the received bytes. */
    acaia_command notification_request;     /**< The notification request of the sequence. */
    acaia_model model;                      /**< The model of the scale. */
    uint8_t phase;                          /**< Idle, active, or closed. */
    uint8_t timer_length;                   /**< The length of the timer item: 3 or 4. */
    uint8_t status_unit_index;              /**< The offset of the unit byte, or 0. */
    bool has_timer;                         /**< Whether the model has a timer. */
    bool decimals_from_status;              /**< Cinco and Pyxis: decimals from the unit. */
    bool sends_timer_messages;              /**< Pyxis2: timer messages give the state. */
    bool sends_heartbeat;                   /**< Whether the scale gets the heartbeat. */
    uint32_t busy;                          /**< A marker while a call is running. */
    bool ready;                             /**< Whether `ACAIA_EVENT_READY` was reported. */
    bool has_seen_frame;                    /**< Whether a valid frame has arrived. */
    bool notification_pending;              /**< Whether the notification request is due. */
    bool identify_pending;                  /**< Whether an identify retry is scheduled. */
    bool awaits_reset_reading;              /**< A reset was sent and not yet seen. */
    bool has_reset_residue;                 /**< Whether `reset_residue` holds a reading. */
    bool has_timer_state;                   /**< Whether `timer_state` is known (Pyxis2). */
    bool has_last_timer;                    /**< Whether `last_timer` holds a reading. */
    bool timer_in_flight;                   /**< A timer command was sent and not written. */
    bool has_timer_written;                 /**< Whether `timer_written_at` is set. */
    acaia_unit status_unit;                 /**< The unit of the last status message. */
    acaia_timer_state timer_state;          /**< The state from the last timer message. */
    acaia_timer last_timer;                 /**< The last timer reading reported. */
    acaia_timer reset_residue;              /**< The reading a scale repeats after a reset. */
    uint8_t timer_counter;                  /**< The counter of the next timer command. */
    uint8_t queue_count;                    /**< The number of queued timer commands. */
    uint8_t queue[ACAIA_TIMER_QUEUE_CAPACITY][2]; /**< Queued timer commands: action, counter. */
    acaia_time_ms latest_time;              /**< The latest time the session was given. */
    acaia_time_ms identify_sent_at;         /**< When the last identify command was sent. */
    acaia_time_ms heartbeat_sent_at;        /**< When the last heartbeat was sent. */
    acaia_time_ms last_frame_time;          /**< When the last valid frame arrived. */
    acaia_time_ms timer_sent_at;            /**< When the timer command in flight was sent. */
    acaia_time_ms timer_written_at;         /**< When the last timer command write ended. */
} acaia_session;

/**
 * Prepares a session for one connection.
 *
 * @param session         The session to initialise.
 * @param model           The model, from `acaia_model_from_name`. Not `ACAIA_MODEL_NONE`.
 * @param sends_heartbeat Whether the scale gets the heartbeat: `acaia_name_needs_heartbeat`.
 * @param intervals       How often the scale is asked to report, or NULL for
 *                        `ACAIA_INTERVALS_STANDARD`.
 * The memory need not be initialised beforehand. A session can be initialised again for a new
 * connection, but not from inside its own effect callback.
 *
 * @return `ACAIA_OK`; `ACAIA_ERR_INVALID_ARGUMENT` when `session` is NULL or `model` is not a
 *         supported model; `ACAIA_ERR_BUSY` when called from inside the effect callback of a
 *         call on the same session (the session is left as it was).
 */
acaia_result acaia_session_init(acaia_session *session, acaia_model model, bool sends_heartbeat,
                                const acaia_intervals *intervals);

/**
 * Begins the connection sequence. Call once, when the link is open and notifications are on.
 *
 * Sends the identify command, after a first heartbeat when the scale gets one.
 *
 * @param session The session.
 * @param now     The current time.
 * @param effects Receives the effects.
 * @return `ACAIA_OK`; `ACAIA_ERR_INVALID_STATE` when the session was started already;
 *         `ACAIA_ERR_INVALID_ARGUMENT` or `ACAIA_ERR_BUSY` as described in this header.
 */
acaia_result acaia_session_start(acaia_session *session, acaia_time_ms now,
                                 const acaia_effect_sink *effects);

/**
 * Processes the value of one notification from the scale.
 *
 * Reports the events of every frame it completes, and `ACAIA_EVENT_READY` before them once the
 * notification request has been sent and the first valid frame has arrived.
 *
 * @param session The session.
 * @param bytes   The notification value. May be NULL when `length` is 0.
 * @param length  The number of bytes.
 * @param now     The current time.
 * @param effects Receives the effects.
 * @return `ACAIA_OK`; `ACAIA_ERR_INVALID_STATE` when the session is not started or is over;
 *         `ACAIA_ERR_INVALID_ARGUMENT` or `ACAIA_ERR_BUSY`.
 */
acaia_result acaia_session_receive(acaia_session *session, const uint8_t *bytes, size_t length,
                                   acaia_time_ms now, const acaia_effect_sink *effects);

/**
 * Does the work that is due at `now`: the identify retry, the notification request, the
 * heartbeat, a queued timer command, and the liveness check.
 *
 * Call it at `acaia_session_next_deadline`, or more often: early calls do nothing. When the
 * scale has been silent for `ACAIA_LIVENESS_TIMEOUT_MS`, it reports `ACAIA_EVENT_LOST` and the
 * session is over.
 *
 * @param session The session.
 * @param now     The current time.
 * @param effects Receives the effects.
 * @return `ACAIA_OK`; `ACAIA_ERR_INVALID_STATE` when the session is not started or is over;
 *         `ACAIA_ERR_INVALID_ARGUMENT` or `ACAIA_ERR_BUSY`.
 */
acaia_result acaia_session_advance(acaia_session *session, acaia_time_ms now,
                                   const acaia_effect_sink *effects);

/**
 * The next time at which `acaia_session_advance` has work to do.
 *
 * Call it after every other session call, and arrange a call to `acaia_session_advance` at that
 * time. The deadline only moves when the session is called.
 *
 * @param session  The session.
 * @param deadline Receives the time.
 * @return true when `deadline` was set; false when the session is not active (not started, or
 *         over) or a pointer is NULL.
 */
bool acaia_session_next_deadline(const acaia_session *session, acaia_time_ms *deadline);

/**
 * Sends the tare command.
 *
 * @param session The session.
 * @param now     The current time.
 * @param effects Receives the send effect.
 * @return `ACAIA_OK`; `ACAIA_ERR_NOT_CONNECTED` before `ACAIA_EVENT_READY` or after the
 *         session ended; `ACAIA_ERR_INVALID_ARGUMENT` or `ACAIA_ERR_BUSY`.
 */
acaia_result acaia_session_tare(acaia_session *session, acaia_time_ms now,
                                const acaia_effect_sink *effects);

/**
 * Sends a timer command, or queues it until `ACAIA_TIMER_COMMAND_SPACING_MS` has passed since
 * the end of the previous timer command write. Each command carries the next counter value.
 *
 * On Onyx and Pyxis2 the timer starts only from the ready state: to restart a stopped timer,
 * send reset, then start. On Pyxis2, the timer state is unknown after a timer command until
 * the scale sends its next timer message.
 *
 * @param session The session.
 * @param action  What the timer is to do.
 * @param now     The current time.
 * @param effects Receives the send effect, when the command can be sent at once.
 * @return `ACAIA_OK`; `ACAIA_ERR_NO_TIMER` for Umbra and Umbra Duo (nothing is sent);
 *         `ACAIA_ERR_QUEUE_FULL` when `ACAIA_TIMER_QUEUE_CAPACITY` commands are waiting;
 *         `ACAIA_ERR_NOT_CONNECTED`, `ACAIA_ERR_INVALID_ARGUMENT`, or `ACAIA_ERR_BUSY`.
 */
acaia_result acaia_session_timer(acaia_session *session, acaia_timer_action action,
                                 acaia_time_ms now, const acaia_effect_sink *effects);

/**
 * Reports that the write of the last timer command has finished. The spacing to the next timer
 * command counts from `now`. Until this call, later timer commands wait, for at most
 * `ACAIA_TIMER_WRITE_TIMEOUT_MS` after the send effect.
 *
 * This is the only session function that may be called from inside the effect callback, so a
 * transport that writes synchronously can report the write as soon as it returns.
 *
 * @param session The session.
 * @param now     The time the write finished.
 * @return `ACAIA_OK`; `ACAIA_ERR_INVALID_STATE` when no timer command write is outstanding,
 *         which includes a report that comes after `ACAIA_TIMER_WRITE_TIMEOUT_MS` (it changes
 *         nothing); `ACAIA_ERR_INVALID_ARGUMENT` when `session` is NULL.
 */
acaia_result acaia_session_timer_written(acaia_session *session, acaia_time_ms now);

/**
 * Sends the status request command. The scale answers with a status message, which arrives as
 * `ACAIA_EVENT_BATTERY` and `ACAIA_EVENT_STATUS`.
 *
 * @param session The session.
 * @param now     The current time.
 * @param effects Receives the send effect.
 * @return As `acaia_session_tare`.
 */
acaia_result acaia_session_request_status(acaia_session *session, acaia_time_ms now,
                                          const acaia_effect_sink *effects);

/**
 * Sends the notification request with new intervals. The scale does not confirm it: the time
 * between the items shows the result.
 *
 * @param session   The session.
 * @param intervals The intervals.
 * @param now       The current time.
 * @param effects   Receives the send effect.
 * @return As `acaia_session_tare`.
 */
acaia_result acaia_session_set_intervals(acaia_session *session, const acaia_intervals *intervals,
                                         acaia_time_ms now, const acaia_effect_sink *effects);

/**
 * Ends the session. Queued timer commands are dropped, and every later call fails until
 * `acaia_session_init` prepares the session for a new connection. No command is needed to end a
 * connection: disconnect.
 *
 * Like every session function except `acaia_session_timer_written`, it returns `ACAIA_ERR_BUSY`
 * when called from inside the effect callback: note what to do, and close after the call.
 *
 * @param session The session.
 * @return `ACAIA_OK`, or `ACAIA_ERR_INVALID_ARGUMENT` or `ACAIA_ERR_BUSY`.
 */
acaia_result acaia_session_close(acaia_session *session);

/**
 * Whether the session has reported `ACAIA_EVENT_READY` and is not over: commands can be sent.
 *
 * @param session The session.
 * @return false when `session` is NULL.
 */
bool acaia_session_is_ready(const acaia_session *session);

#ifdef __cplusplus
}
#endif

#endif /* ACAIA_SESSION_H */
