/// The behaviour of a simulated Onyx, without any input or output of its own.
///
/// The owner passes in the commands the application writes and the current time. The simulator
/// answers with the notifications a scale would send. It follows the Acaia Open Protocol:
/// it starts sending after the identify command, sends a weight and a timer item every 100 ms,
/// sends its battery level in a status message every second, and answers a status request with
/// a status message at once.
struct SimulatedScaleCore: Sendable {
    /// The time between two event messages.
    static let eventInterval: Milliseconds = 100

    /// The time between two status messages.
    static let statusInterval: Milliseconds = 1_000

    /// The longest period for which missed event messages are sent late. Older ones are skipped.
    static let maxCatchUp: Milliseconds = 1_000

    /// The number of decimal places of the simulated weight, which is in grams.
    static let decimalPlaces: UInt8 = 1

    /// The battery level a simulated scale reports unless told otherwise.
    static let defaultBatteryPercent: UInt8 = 87

    /// The length of one timer step, a tenth of a second.
    private static let timerStep: Milliseconds = 100

    /// The number of timer steps in one second.
    private static let stepsPerSecond = 10

    /// The number of seconds in one minute.
    private static let secondsPerMinute = 60

    /// Every command the simulator recognises.
    private static let commands: [Command] = [
        .heartbeat, .identify, .tare, .statusRequest,
    ]

    /// The index in a frame of the counter of a timer command.
    private static let counterIndex = Frame.prefixLength

    /// The index in a frame of the weight interval of a notification request.
    private static let weightIntervalIndex = Frame.prefixLength + 2

    /// The index in a frame of the battery interval of a notification request.
    private static let batteryIntervalIndex = Frame.prefixLength + 4

    /// The index in a frame of the timer interval of a notification request.
    private static let timerIntervalIndex = Frame.prefixLength + 6

    /// The length of one tenth of a second.
    private static let tenth: Milliseconds = 100

    /// The time between two event messages. The notification request sets it.
    private var currentEventInterval = SimulatedScaleCore.eventInterval

    /// The state of the simulated timer.
    private enum TimerPhase: Equatable, Sendable {
        /// At zero and not counting.
        case ready

        /// Counting since the given time.
        case running(since: Milliseconds)

        /// Not counting, and holding the given elapsed time.
        case stopped(elapsed: Milliseconds)
    }

    /// The battery level the simulator reports.
    let batteryPercent: UInt8

    /// The commands received so far, in order.
    private(set) var receivedCommands: [Command] = []

    /// The number of writes that were not a known command frame.
    private(set) var unrecognisedWriteCount = 0

    /// The load on the platform, in tenths of a gram.
    private var load = 0

    /// The load at the last tare, in tenths of a gram.
    private var tareOffset = 0

    /// The weight in the previous event message, used to decide whether the weight is stable.
    private var previousNet: Int?

    /// The state of the timer.
    private var timer = TimerPhase.ready

    /// When to send the next event message, or `nil` before the identify command.
    private var nextEvent: Milliseconds?

    /// When to send the next status message, or `nil` before the identify command.
    private var nextStatus: Milliseconds?

    /// Creates a simulated scale with an empty platform.
    ///
    /// - Parameter batteryPercent: The battery level to report.
    init(batteryPercent: UInt8 = SimulatedScaleCore.defaultBatteryPercent) {
        self.batteryPercent = batteryPercent
    }

    /// Puts a load on the platform.
    ///
    /// - Parameter tenthsOfGram: The total load, in tenths of a gram.
    mutating func setLoad(tenthsOfGram: Int) {
        load = tenthsOfGram
    }

    /// Processes one write from the application.
    ///
    /// - Parameters:
    ///   - bytes: The bytes of the write. A command is recognised only as one whole frame.
    ///   - now: The current time.
    mutating func receive(_ bytes: [UInt8], at now: Milliseconds) {
        guard let command = Self.command(for: bytes) else {
            unrecognisedWriteCount += 1
            return
        }
        receivedCommands.append(command)
        switch command {
        case .heartbeat:
            break
        case .eventIntervals(let weight, _, _):
            // Like Onyx, the simulated scale sends the timer with every weight, and the
            // battery level in the status message.
            setEventInterval(tenths: weight, at: now)
        case .identify:
            if nextEvent == nil {
                nextEvent = now + currentEventInterval
                nextStatus = now + Self.eventInterval
            }
        case .tare:
            tareOffset = load
        case .timer(let action, _):
            timer = Self.timer(timer, after: action, at: now)
        case .statusRequest:
            // Before the identify command the scale stays silent.
            nextStatus = nextStatus.map { _ in now }
        }
    }

    /// The command that a write holds, or `nil` when the write is not one whole command frame.
    private static func command(for bytes: [UInt8]) -> Command? {
        if let command = commands.first(where: { $0.frame.bytes == bytes }) {
            return command
        }
        // A timer command carries a counter, and a notification request its intervals.
        guard bytes.count > timerIntervalIndex else {
            return bytes.count > counterIndex ? timerCommand(for: bytes) : nil
        }
        let request = Command.eventIntervals(
            weight: bytes[weightIntervalIndex],
            battery: bytes[batteryIntervalIndex],
            timer: bytes[timerIntervalIndex]
        )
        return request.frame.bytes == bytes ? request : nil
    }

    /// The timer command that a write holds, with any value of its counter.
    private static func timerCommand(for bytes: [UInt8]) -> Command? {
        let timers = TimerAction.allCases.map { Command.timer($0, counter: bytes[counterIndex]) }
        return timers.first { $0.frame.bytes == bytes }
    }

    /// Changes the time between two event messages. When the interval is a new one and the
    /// scale has started sending, the next message follows a whole interval later.
    private mutating func setEventInterval(tenths: UInt8, at now: Milliseconds) {
        let interval = Milliseconds(max(tenths, 1)) * Self.tenth
        guard interval != currentEventInterval else {
            return
        }
        currentEventInterval = interval
        nextEvent = nextEvent.map { _ in now + interval }
    }

    /// Produces the notifications that are due at `now`.
    ///
    /// - Parameter now: The current time.
    /// - Returns: The value of each notification, in order. Each one holds one frame.
    mutating func advance(to now: Milliseconds) -> [[UInt8]] {
        guard let firstEvent = nextEvent, let firstStatus = nextStatus else {
            return []
        }
        let eventTimes = Array(stride(from: max(firstEvent, now - Self.maxCatchUp), through: now, by: currentEventInterval))
        let events = eventTimes.map { eventNotification(at: $0) }
        nextEvent = (eventTimes.last ?? firstEvent - currentEventInterval) + currentEventInterval
        guard firstStatus <= now else {
            return events
        }
        nextStatus = now + Self.statusInterval
        let status = Frame(
            type: MessageType.status.rawValue,
            payload: StatusMessage.payload(batteryPercent: batteryPercent)
        )
        return events + [status.bytes]
    }

    /// Builds the event message for one point in time.
    private mutating func eventNotification(at time: Milliseconds) -> [UInt8] {
        let net = load - tareOffset
        let weight = WeightReading(
            rawValue: UInt32(clamping: abs(net)),
            decimalPlaces: Self.decimalPlaces,
            isStable: previousNet.map { $0 == net } ?? true,
            isNegative: net < 0
        )
        previousNet = net
        let items: [EventItem] = [.weight(weight), .timer(timerReading(at: time))]
        return Frame(type: MessageType.event.rawValue, payload: EventMessage.payload(of: items)).bytes
    }

    /// The timer item for one point in time.
    private func timerReading(at time: Milliseconds) -> TimerReading {
        let (elapsed, state): (Milliseconds, TimerState) = switch timer {
        case .ready: (0, .ready)
        case .running(let since): (max(time - since, 0), .running)
        case .stopped(let elapsed): (elapsed, .stopped)
        }
        let steps = elapsed / Self.timerStep
        let seconds = steps / Self.stepsPerSecond
        return TimerReading(
            minutes: UInt8(clamping: seconds / Self.secondsPerMinute),
            seconds: UInt8(seconds % Self.secondsPerMinute),
            tenths: UInt8(steps % Self.stepsPerSecond),
            state: state
        )
    }

    /// The timer state after a timer command. See section 5.5 of the protocol.
    private static func timer(_ phase: TimerPhase, after action: TimerAction, at now: Milliseconds) -> TimerPhase {
        switch (action, phase) {
        case (.start, .ready): .running(since: now)
        case (.stop, .running(let since)): .stopped(elapsed: now - since)
        case (.reset, _): .ready
        default: phase
        }
    }
}
