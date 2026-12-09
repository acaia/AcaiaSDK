import Foundation

/// A point in time, or a length of time, in milliseconds.
typealias Milliseconds = Int

/// The time constants of a session. See section 4 of the Acaia Open Protocol.
struct SessionTiming: Equatable, Sendable {
    /// The time between two heartbeat commands.
    let heartbeatInterval: Milliseconds

    /// The time between the identify command and the notification request command.
    let notificationRequestDelay: Milliseconds

    /// The time without a valid frame after which the connection counts as lost.
    let livenessTimeout: Milliseconds

    /// The time after an identify command at which it is sent again, when the scale has sent
    /// no message by then.
    let identifyRetryInterval: Milliseconds

    /// Creates a set of time constants.
    init(
        heartbeatInterval: Milliseconds,
        notificationRequestDelay: Milliseconds,
        livenessTimeout: Milliseconds,
        identifyRetryInterval: Milliseconds = 1_000
    ) {
        self.heartbeatInterval = heartbeatInterval
        self.notificationRequestDelay = notificationRequestDelay
        self.livenessTimeout = livenessTimeout
        self.identifyRetryInterval = identifyRetryInterval
    }

    /// The values the protocol specifies.
    static let standard = SessionTiming(
        heartbeatInterval: 2_000,
        notificationRequestDelay: 150,
        livenessTimeout: 5_000
    )
}

/// A source of monotonic time that can also wait.
protocol SessionClock: Sendable {
    /// The current time. Only differences between two values are meaningful.
    var now: Milliseconds { get }

    /// Waits until `now` reaches `deadline`. Returns at once when it already has.
    ///
    /// - Throws: `CancellationError` when the task is cancelled while waiting.
    func sleep(until deadline: Milliseconds) async throws
}

/// The clock of the device.
struct SystemClock: SessionClock {
    /// The number of nanoseconds in one millisecond.
    private static let nanosecondsPerMillisecond: UInt64 = 1_000_000

    /// The time since the device started, not counting time spent asleep.
    var now: Milliseconds {
        Milliseconds(DispatchTime.now().uptimeNanoseconds / Self.nanosecondsPerMillisecond)
    }

    /// Waits for the time that remains until `deadline`. See `SessionClock.sleep(until:)`.
    func sleep(until deadline: Milliseconds) async throws {
        let remaining = deadline - now
        guard remaining > 0 else {
            return
        }
        try await Task.sleep(nanoseconds: UInt64(remaining) * Self.nanosecondsPerMillisecond)
    }
}

/// Something a session reports to its owner.
enum SessionEvent: Equatable, Sendable {
    /// The connection sequence is complete and the scale is sending data.
    case ready

    /// The scale reported a weight.
    case weight(WeightReading)

    /// The scale reported its timer.
    case timer(TimerReading)

    /// The scale reported its battery level.
    case battery(percent: UInt8)

    /// The scale sent a status message.
    case status(StatusReading)

    /// A frame was received and rejected.
    case frameRejected(FrameAssembler.Failure)

    /// No valid frame arrived within the liveness timeout. The session is over.
    case lost
}

/// The protocol logic of one connection, without any input or output of its own.
///
/// The owner tells the session what happened and when: the link opened, bytes arrived, time
/// passed. The session answers with effects: commands to send and events to report. Because time
/// is a parameter, tests run the whole connection sequence without waiting.
struct SessionCore: Sendable {
    /// Something the owner must do.
    enum Effect: Equatable, Sendable {
        /// Write this command to the scale.
        case send(Command)

        /// Report this event.
        case report(SessionEvent)
    }

    /// The stage of the session.
    private enum Phase: Sendable {
        /// Created, and `start(at:)` has not been called.
        case idle

        /// The connection sequence is running or complete.
        case active

        /// The session is over.
        case closed
    }

    /// The time constants in use.
    private let timing: SessionTiming

    /// The notification request of the connection sequence.
    private let notificationRequest: Command

    /// The length of the timer item the connected model sends.
    private let timerLength: TimerItemLength

    /// Whether the decimal places of a weight come from the unit in the status message.
    private let readsDecimalPlacesFromStatus: Bool

    /// The index of the unit byte in the status message of the connected model, or `nil`.
    private let statusUnitIndex: Int?

    /// Whether the connected model sends timer messages.
    private let sendsTimerMessages: Bool

    /// The first payload byte of the next timer command. It wraps around after 255.
    private var timerCounter: UInt8 = 0

    /// The timer state the last timer message gave, on a model that sends timer messages.
    /// `nil` before the first one, and after a timer command from the application.
    private var timerState: TimerState?

    /// The last timer reading reported.
    private var lastTimer: TimerReading?

    /// The unit from the last status message. Grams until a status message arrives.
    private var statusUnit = WeightUnit.grams

    /// The stage of the session.
    private var phase = Phase.idle

    /// Finds frames in the received bytes.
    private var assembler: FrameAssembler

    /// When to send the notification request, or `nil` once it has been sent.
    private var notificationRequestDeadline: Milliseconds?

    /// Whether a reset command has been sent and the scale has not shown its result yet.
    private var awaitsResetReading = false

    /// The timer item a scale repeats after a reset. On some models its tenths are not zero.
    /// `nil` when the timer has moved on since the reset.
    private var resetResidue: TimerReading?

    /// When to send the identify command again, or `nil` once the scale has answered.
    private var identifyRetryDeadline: Milliseconds?

    /// Whether the connected scale needs the heartbeat command.
    private let sendsHeartbeat: Bool

    /// When to send the next heartbeat, or `nil` when the scale needs none.
    private var heartbeatDeadline: Milliseconds?

    /// When the last valid frame arrived. Before the first frame, when the session started.
    private var lastFrameTime: Milliseconds = 0

    /// Whether at least one valid frame has arrived.
    private var hasSeenFrame = false

    /// Whether `ready` has been reported.
    private var isReady = false

    /// Creates a session for one connection.
    ///
    /// - Parameters:
    ///   - model: The model of the connected scale.
    ///   - sendsHeartbeat: Whether to send the heartbeat command. See section 5.1 of the Acaia Open
    ///     Protocol.
    ///   - timing: The time constants. Tests pass shorter ones.
    ///   - intervals: How often the scale is asked to report.
    init(
        model: ScaleModel,
        sendsHeartbeat: Bool = false,
        timing: SessionTiming = .standard,
        intervals: EventIntervals = .standard
    ) {
        self.sendsHeartbeat = sendsHeartbeat
        self.timing = timing
        notificationRequest = .eventIntervals(intervals)
        assembler = FrameAssembler()
        timerLength = model.timerItemLength
        readsDecimalPlacesFromStatus = model.readsDecimalPlacesFromStatus
        statusUnitIndex = model.statusUnitIndex
        sendsTimerMessages = model.sendsTimerMessages
    }

    /// The next time `advance(to:)` has work to do, or `nil` when the session is not active.
    var nextDeadline: Milliseconds? {
        guard phase == .active else {
            return nil
        }
        let liveness = lastFrameTime + timing.livenessTimeout
        return [notificationRequestDeadline, identifyRetryDeadline, heartbeatDeadline, liveness].compactMap { $0 }.min()
    }

    /// Begins the connection sequence. Call once, when the link is open and notifications are on.
    ///
    /// - Parameter now: The current time.
    /// - Returns: The identify command, after the first heartbeat when the scale needs one.
    mutating func start(at now: Milliseconds) -> [Effect] {
        guard phase == .idle else {
            return []
        }
        phase = .active
        lastFrameTime = now
        guard sendsHeartbeat else {
            return identify(at: now).map(Effect.send)
        }
        heartbeatDeadline = now + timing.heartbeatInterval
        return ([.heartbeat] + identify(at: now)).map(Effect.send)
    }

    /// Processes bytes from the scale.
    ///
    /// - Parameters:
    ///   - bytes: The value of one notification.
    ///   - now: The current time.
    /// - Returns: The events decoded from the frames that are now complete.
    mutating func receive(_ bytes: [UInt8], at now: Milliseconds) -> [Effect] {
        guard phase == .active else {
            return []
        }
        let step = assembler.feeding(bytes)
        assembler = step.assembler
        var events: [SessionEvent] = []
        for output in step.outputs {
            events += self.events(for: output)
        }
        let frameArrived = step.outputs.contains { output in
            if case .frame = output { true } else { false }
        }
        if frameArrived {
            lastFrameTime = now
            hasSeenFrame = true
            // The scale has taken the identify command.
            identifyRetryDeadline = nil
        }
        return (readyEventIfDue() + events).map(Effect.report)
    }

    /// Does the work that is due at `now`: the identify retry, the notification request,
    /// heartbeats when the scale needs them, and the liveness check.
    ///
    /// - Parameter now: The current time.
    /// - Returns: The commands to send, or `lost` when the scale has gone silent.
    mutating func advance(to now: Milliseconds) -> [Effect] {
        guard phase == .active else {
            return []
        }
        guard now - lastFrameTime < timing.livenessTimeout else {
            phase = .closed
            return [.report(.lost)]
        }
        let commands = identifyRetryIfDue(at: now) + notificationRequestIfDue(at: now) + heartbeatIfDue(at: now)
        return commands.map(Effect.send) + readyEventIfDue().map(Effect.report)
    }

    /// Builds the next timer command. Each one carries the next value of the counter.
    ///
    /// A model that sends timer messages reports only the changes made on the scale itself, so
    /// its timer state is unknown from here until its next timer message.
    ///
    /// - Parameter action: What the timer is to do.
    /// - Returns: The command to send.
    mutating func timerCommand(_ action: TimerAction) -> Command {
        defer { timerCounter &+= 1 }
        timerState = nil
        awaitsResetReading = awaitsResetReading || action == .reset
        return .timer(action, counter: timerCounter)
    }

    /// Ends the session. Later calls produce no effects.
    mutating func close() {
        phase = .closed
    }

    /// Sends the identify command again when the scale has not answered the last one. A scale
    /// that was not ready for the first one would otherwise stay silent.
    private mutating func identifyRetryIfDue(at now: Milliseconds) -> [Command] {
        guard let deadline = identifyRetryDeadline, now >= deadline else {
            return []
        }
        return identify(at: now)
    }

    /// Sends the identify command, and schedules the notification request and the next try.
    private mutating func identify(at now: Milliseconds) -> [Command] {
        notificationRequestDeadline = now + timing.notificationRequestDelay
        identifyRetryDeadline = now + timing.identifyRetryInterval
        return [.identify]
    }

    /// Sends the notification request once its delay has passed.
    private mutating func notificationRequestIfDue(at now: Milliseconds) -> [Command] {
        guard let deadline = notificationRequestDeadline, now >= deadline else {
            return []
        }
        notificationRequestDeadline = nil
        return [notificationRequest]
    }

    /// Sends a heartbeat when one is due. A late heartbeat is not followed by a burst.
    private mutating func heartbeatIfDue(at now: Milliseconds) -> [Command] {
        guard let deadline = heartbeatDeadline, now >= deadline else {
            return []
        }
        heartbeatDeadline = now + timing.heartbeatInterval
        return [.heartbeat]
    }

    /// Reports `ready` once: when the notification request has been sent and a frame has arrived.
    private mutating func readyEventIfDue() -> [SessionEvent] {
        guard !isReady, notificationRequestDeadline == nil, hasSeenFrame else {
            return []
        }
        isReady = true
        return [.ready]
    }

    /// Decodes one output of the frame assembler, and keeps the unit of a status message.
    private mutating func events(for output: FrameAssembler.Output) -> [SessionEvent] {
        switch output {
        case .failure(let failure):
            return [.frameRejected(failure)]
        case .frame(let frame):
            switch MessageType(rawValue: frame.type) {
            case .event?:
                return EventMessage.items(in: frame.payload, timerLength: timerLength).map { event(for: $0) }
            case .timer?:
                return timerEvents(forMessage: frame.payload)
            case .status?:
                guard let reading = StatusMessage.reading(in: frame.payload, unitIndex: statusUnitIndex) else {
                    return []
                }
                statusUnit = reading.unit ?? statusUnit
                return [.battery(percent: reading.batteryPercent), .status(reading)]
            default:
                return []
            }
        }
    }

    /// Converts one item of an event message. On the models that need it, the weight takes its
    /// decimal places from the unit of the last status message.
    /// A timer item without a state byte takes the state of the last timer message.
    private mutating func event(for item: EventItem) -> SessionEvent {
        switch item {
        case .weight(let reading):
            return .weight(readsDecimalPlacesFromStatus ? reading.withDecimalPlaces(for: statusUnit) : reading)
        case .timer(let item):
            let reading = withoutResetResidue(item)
            let timer = sendsTimerMessages && reading.state == nil ? reading.with(state: timerState) : reading
            lastTimer = timer
            return .timer(timer)
        case .battery(let percent):
            return .battery(percent: percent)
        }
    }

    /// Reports the timer as zero after a reset, for as long as the scale repeats the same item
    /// with zero minutes and zero seconds. On some models the tenths of that item are not zero:
    /// Pearl sends `00 00 02` after every reset, which would read 0.2 seconds.
    private mutating func withoutResetResidue(_ reading: TimerReading) -> TimerReading {
        if awaitsResetReading, reading.minutes == 0, reading.seconds == 0 {
            awaitsResetReading = false
            resetResidue = reading
        }
        guard reading == resetResidue else {
            // The timer shows another value: the command has not taken effect yet, or the
            // timer is counting again.
            resetResidue = nil
            return reading
        }
        return TimerReading(minutes: 0, seconds: 0, tenths: 0, state: reading.state)
    }

    /// Applies a timer message: the scale tells that its timer started, stopped, or was reset
    /// on the scale itself. See section 6.8 of the Acaia Open Protocol.
    ///
    /// - Parameter payload: The payload of the message: a byte to ignore, then the action.
    /// - Returns: The last timer reading with its new state, or nothing when no reading has
    ///   arrived yet, the model sends no timer messages, or the action is not known.
    private mutating func timerEvents(forMessage payload: [UInt8]) -> [SessionEvent] {
        guard sendsTimerMessages, let action = payload.last.flatMap(TimerAction.init(rawValue:)) else {
            return []
        }
        switch action {
        case .start:
            timerState = .running
        case .reset:
            timerState = .ready
            lastTimer = .zero
        case .stop:
            timerState = .stopped
        }
        guard let timer = lastTimer?.with(state: timerState) else {
            return []
        }
        lastTimer = timer
        return [.timer(timer)]
    }
}
