import Foundation

/// What a timer command asks the scale to do.
enum TimerAction: UInt8, CaseIterable, Equatable, Sendable {
    /// Start counting.
    case start = 0x00

    /// Return to zero and to the ready state.
    case reset = 0x01

    /// Stop counting and keep the value.
    case stop = 0x02
}

/// A command an application sends to a scale.
///
/// These are the only messages the SDK sends. See section 5 of the Acaia Open Protocol.
enum Command: Equatable, Sendable {
    /// Tells the scale the application is still connected. Sent every 2 seconds.
    case heartbeat

    /// Identifies the application to the scale.
    case identify

    /// Sets the current weight as zero.
    case tare

    /// The notification request: asks the scale to send event messages at the given intervals,
    /// the weight and the timer in tenths of a second, the battery level in tens of seconds.
    case eventIntervals(weight: UInt8, battery: UInt8, timer: UInt8)

    /// Starts, stops, or resets the timer. `counter` is the first payload byte, which goes up
    /// by one with every timer command of a connection.
    case timer(TimerAction, counter: UInt8 = 0)

    /// Asks the scale to send a status message.
    case statusRequest

    /// The notification request with the standard intervals: the weight every 0.1 seconds, the
    /// battery level every 20 seconds, and the timer every 0.5 seconds.
    static let notificationRequest = Command.eventIntervals(.standard)

    /// The identification string every application sends.
    private static let identity = Array("012345678901234".utf8)

    /// The unit of the weight and timer intervals, in seconds.
    private static let tenthOfSecond = 0.1

    /// The unit of the battery interval, in seconds.
    private static let tenSeconds = 10.0

    /// The command that asks for event messages at the given intervals.
    ///
    /// - Parameter intervals: The intervals in seconds. Each one is rounded to its unit and
    ///   kept between 1 and 255 units.
    static func eventIntervals(_ intervals: EventIntervals) -> Command {
        .eventIntervals(
            weight: intervalByte(seconds: intervals.weight, unit: tenthOfSecond),
            battery: intervalByte(seconds: intervals.battery, unit: tenSeconds),
            timer: intervalByte(seconds: intervals.timer, unit: tenthOfSecond)
        )
    }

    /// Converts an interval in seconds to a number of units.
    ///
    /// - Parameters:
    ///   - seconds: The interval. It is rounded to a whole number of units.
    ///   - unit: The length of one unit in seconds.
    /// - Returns: The units, kept between 1 and 255. A value that is not a number gives 1.
    static func intervalByte(seconds: Double, unit: Double) -> UInt8 {
        let units = (seconds / unit).rounded()
        guard units >= 1 else {
            return 1
        }
        return units >= Double(UInt8.max) ? .max : UInt8(units)
    }

    /// The payload of the notification request for intervals in the units of the protocol.
    private static func notificationRequestPayload(weight: UInt8, battery: UInt8, timer: UInt8) -> [UInt8] {
        [0x09, 0x00, weight, 0x01, battery, 0x02, timer, 0x03, 0x04]
    }

    /// The constant payload of the heartbeat.
    private static let heartbeatPayload: [UInt8] = [0x02, 0x00]

    /// The first payload byte of the tare and status request commands. It is always zero.
    private static let leadingByte: UInt8 = 0x00

    /// The frame to write to the scale for this command.
    var frame: Frame {
        switch self {
        case .heartbeat:
            Frame(type: MessageType.heartbeat.rawValue, payload: Self.heartbeatPayload)
        case .identify:
            Frame(type: MessageType.identify.rawValue, payload: Self.identity)
        case .eventIntervals(let weight, let battery, let timer):
            Frame(
                type: MessageType.event.rawValue,
                payload: Self.notificationRequestPayload(weight: weight, battery: battery, timer: timer)
            )
        case .tare:
            Frame(type: MessageType.tare.rawValue, payload: [Self.leadingByte])
        case .timer(let action, let counter):
            Frame(type: MessageType.timer.rawValue, payload: [counter, action.rawValue])
        case .statusRequest:
            Frame(type: MessageType.statusRequest.rawValue, payload: [Self.leadingByte])
        }
    }
}
