import Foundation

/// A weight reading from a scale.
public struct Weight: Equatable, Sendable {
    /// The unit of a weight reading.
    public enum Unit: Equatable, Sendable {
        /// Grams.
        case grams

        /// Ounces.
        case ounces
    }

    /// The weight in `unit`. Negative when the load is below the tare point.
    public let value: Decimal

    /// The unit the scale is set to.
    public let unit: Unit

    /// The number of digits the scale reports after the decimal point.
    public let decimalPlaces: Int

    /// `true` when the weight has settled, `false` while it is still changing.
    public let isStable: Bool

    /// The weight as a floating-point number, for arithmetic such as flow rate.
    public var doubleValue: Double {
        NSDecimalNumber(decimal: value).doubleValue
    }

    /// Creates a weight reading.
    ///
    /// - Parameters:
    ///   - value: The weight in `unit`.
    ///   - unit: The unit.
    ///   - decimalPlaces: The number of digits after the decimal point.
    ///   - isStable: Whether the weight has settled.
    public init(value: Decimal, unit: Unit, decimalPlaces: Int, isStable: Bool) {
        self.value = value
        self.unit = unit
        self.decimalPlaces = decimalPlaces
        self.isStable = isStable
    }

    /// Converts a decoded weight item.
    init(_ reading: WeightReading) {
        self.init(
            value: reading.value,
            unit: reading.unit == .ounces ? .ounces : .grams,
            decimalPlaces: Int(reading.decimalPlaces),
            isStable: reading.isStable
        )
    }
}

/// The timer of a scale.
public struct ScaleTimer: Equatable, Sendable {
    /// The state of a scale's timer.
    public enum State: Equatable, Sendable {
        /// The timer is at zero and not counting.
        case ready

        /// The timer is counting.
        case running

        /// The timer is not counting and keeps its value.
        case stopped
    }

    /// The elapsed time in seconds, with a resolution of 0.1 s.
    public let elapsed: TimeInterval

    /// The timer state, or `nil` when it is not known.
    ///
    /// Onyx reports the state with every reading. Pyxis2 reports it when its timer changes on
    /// the scale itself, so the state is `nil` before the first such change and again after
    /// each timer command of the application. The other models do not report it.
    public let state: State?

    /// Creates a timer reading.
    ///
    /// - Parameters:
    ///   - elapsed: The elapsed time in seconds.
    ///   - state: The timer state, or `nil` when it is not known.
    public init(elapsed: TimeInterval, state: State?) {
        self.elapsed = elapsed
        self.state = state
    }

    /// The number of timer steps in one second.
    private static let tenthsPerSecond = 10.0

    /// Converts a decoded timer item.
    init(_ reading: TimerReading) {
        let state: State? = reading.state.map {
            switch $0 {
            case .ready: .ready
            case .running: .running
            case .stopped: .stopped
            }
        }
        self.init(elapsed: Double(reading.elapsedTenths) / Self.tenthsPerSecond, state: state)
    }
}

/// The status of a scale.
///
/// A scale sends its status from time to time, and after ``AcaiaScale/requestStatus()``.
public struct ScaleStatus: Equatable, Sendable {
    /// The highest battery level, in percent.
    static let fullBattery = 100

    /// The battery level in percent, 0 to 100.
    public let batteryPercent: Int

    /// The unit the scale is set to, or `nil` when the scale does not report it in its status.
    /// Onyx does not: read the unit from ``Weight/unit``.
    public let unit: Weight.Unit?

    /// Creates a status.
    ///
    /// - Parameters:
    ///   - batteryPercent: The battery level in percent.
    ///   - unit: The unit the scale is set to, or `nil` when it is not known.
    public init(batteryPercent: Int, unit: Weight.Unit?) {
        self.batteryPercent = batteryPercent
        self.unit = unit
    }

    /// Converts a decoded status message. A battery level above 100 % becomes 100 %.
    init(_ reading: StatusReading) {
        self.init(
            batteryPercent: min(Int(reading.batteryPercent), Self.fullBattery),
            unit: reading.unit.map { $0 == .ounces ? .ounces : .grams }
        )
    }
}

/// A scale found by ``AcaiaCentral/scan()``.
public struct DiscoveredScale: Identifiable, Hashable, Sendable {
    /// The identifier the system assigned to the scale. It is stable on one device, and differs
    /// between devices.
    public let id: UUID

    /// The Bluetooth name the scale advertises.
    public let name: String

    /// The signal strength in dBm when the scale was found, or `nil` when it is not known.
    public let rssi: Int?

    /// Whether the scale has a timer. Umbra and Umbra Duo have none. A scale whose name begins with
    /// `ACAIAS` but not with `ACAIAS-P` is treated as Umbra.
    public var hasTimer: Bool {
        model.hasTimer
    }

    /// The model identified from the name.
    let model: ScaleModel

    /// Whether the scale gets the heartbeat command: the original Pearl, or a Lunar with the same
    /// name prefix. See section 5.1 of the Acaia Open Protocol.
    var needsHeartbeat: Bool {
        ScaleModel.needsHeartbeat(advertisedName: name)
    }

    /// Creates a discovered scale from a scan result.
    init(id: UUID, name: String, rssi: Int?, model: ScaleModel) {
        self.id = id
        self.name = name
        self.rssi = rssi
        self.model = model
    }

    /// Creates a value for previews and tests.
    ///
    /// ``AcaiaCentral/connect(to:)`` accepts only scales that the current scan reported, so a
    /// value created here cannot be connected to unless a scan has found the same scale.
    ///
    /// - Parameters:
    ///   - id: The identifier of the scale.
    ///   - name: The Bluetooth name. It must be the name of a supported model.
    ///   - rssi: The signal strength in dBm, or `nil`.
    /// - Returns: `nil` when the name is not the name of a supported model.
    public init?(id: UUID, name: String, rssi: Int? = nil) {
        guard let model = ScaleModel(advertisedName: name) else {
            return nil
        }
        self.init(id: id, name: name, rssi: rssi, model: model)
    }
}

/// How often a scale reports the weight, the timer, and the battery level.
///
/// See section 5.3 of the Acaia Open Protocol. Not every model follows every interval: the rate
/// of the updates shows what the connected scale does.
public struct EventIntervals: Equatable, Sendable {
    /// The time between two weight reports in seconds, from 0.1 to 25.5, in steps of 0.1.
    public var weight: TimeInterval

    /// The time between two timer reports in seconds, from 0.1 to 25.5, in steps of 0.1.
    public var timer: TimeInterval

    /// The time between two battery reports in seconds, from 10 to 2550, in steps of 10.
    public var battery: TimeInterval

    /// Creates a set of intervals. A value outside its range becomes the nearest end of the
    /// range when it is sent, and a value between two steps is rounded.
    ///
    /// - Parameters:
    ///   - weight: The time between two weight reports in seconds.
    ///   - timer: The time between two timer reports in seconds.
    ///   - battery: The time between two battery reports in seconds.
    public init(weight: TimeInterval = 0.1, timer: TimeInterval = 0.5, battery: TimeInterval = 20) {
        self.weight = weight
        self.timer = timer
        self.battery = battery
    }

    /// The intervals a new connection starts with: the weight every 0.1 seconds, the timer every
    /// 0.5 seconds, and the battery level every 20 seconds.
    public static let standard = EventIntervals()
}

/// The bytes of one Bluetooth write or one Bluetooth notification, for diagnostics.
///
/// A packet is not always one frame: a frame from the scale can be split over several
/// notifications, and one notification can hold more than one frame. Packets from the scale can
/// also hold messages that this SDK does not decode. The Acaia Open Protocol describes the ones
/// it does.
public struct RawPacket: Equatable, Sendable {
    /// The direction of a packet.
    public enum Direction: Equatable, Sendable {
        /// Written by the SDK to the scale.
        case sent

        /// Notified by the scale.
        case received
    }

    /// The direction of the packet.
    public let direction: Direction

    /// The bytes of the packet.
    public let bytes: [UInt8]

    /// When the SDK wrote or received the packet.
    public let timestamp: Date

    /// The bytes in uppercase hexadecimal, separated by spaces, for example `EF DD 00 02 00 02 00`.
    public var hexString: String {
        bytes.map { String(format: "%02X", $0) }.joined(separator: " ")
    }

    /// Creates a packet.
    ///
    /// - Parameters:
    ///   - direction: The direction.
    ///   - bytes: The bytes.
    ///   - timestamp: When the packet was written or received.
    public init(direction: Direction, bytes: [UInt8], timestamp: Date = Date()) {
        self.direction = direction
        self.bytes = bytes
        self.timestamp = timestamp
    }
}

/// Why a connection to a scale ended.
public enum DisconnectReason: Equatable, Sendable {
    /// The application disconnected, or cancelled the connection attempt.
    case requested

    /// The link dropped, or the scale stopped sending data.
    case connectionLost
}

/// The state of the connection to a scale.
public enum ConnectionState: Equatable, Sendable {
    /// The scale is connected and sending data.
    case connected

    /// The connection ended. An ``AcaiaScale`` does not reconnect; connect again to get a new one.
    case disconnected(DisconnectReason)
}

/// An error reported by the SDK.
public enum AcaiaError: Error, Equatable, Sendable {
    /// Why Bluetooth cannot be used.
    public enum BluetoothIssue: Equatable, Sendable {
        /// Bluetooth is switched off.
        case poweredOff

        /// The application is not allowed to use Bluetooth.
        case unauthorized

        /// The device does not support Bluetooth Low Energy.
        case unsupported
    }

    /// Bluetooth cannot be used.
    case bluetoothUnavailable(BluetoothIssue)

    /// The scale is not known. Connect to a scale that the current scan reported.
    case scaleNotFound

    /// The connection could not be established.
    case connectionFailed

    /// The scale did not accept the connection in time.
    case connectionTimedOut

    /// The device does not offer the service this SDK uses.
    case serviceNotFound

    /// The link dropped, or the scale stopped sending data.
    case connectionLost

    /// The scale is no longer connected.
    case notConnected
}

extension AcaiaError: LocalizedError {
    /// A short description of the error, in English.
    public var errorDescription: String? {
        switch self {
        case .bluetoothUnavailable(.poweredOff): "Bluetooth is switched off."
        case .bluetoothUnavailable(.unauthorized): "This app is not allowed to use Bluetooth."
        case .bluetoothUnavailable(.unsupported): "This device does not support Bluetooth Low Energy."
        case .scaleNotFound: "The scale was not found. Scan again."
        case .connectionFailed: "The connection could not be established."
        case .connectionTimedOut: "The scale did not respond in time."
        case .serviceNotFound: "The device is not a supported scale."
        case .connectionLost: "The connection to the scale was lost."
        case .notConnected: "The scale is not connected."
        }
    }
}
