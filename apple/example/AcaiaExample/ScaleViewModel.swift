import AcaiaSDK
import Foundation
import Observation

/// One line of the raw data log.
struct LoggedPacket: Identifiable, Equatable {
    /// The position of the line in the log, counted from the first packet.
    let id: Int

    /// When the packet was written or received, as hours, minutes, seconds, and milliseconds.
    let time: String

    /// Whether the app wrote the packet. Otherwise the scale sent it.
    let isSent: Bool

    /// The bytes of the packet in hexadecimal.
    let hex: String
}

/// The state of the scale screen: the latest readings of one connected scale, and its commands.
@MainActor
@Observable
final class ScaleViewModel {
    /// The most lines the raw data log keeps. Onyx sends about eleven packets per second.
    static let maxLogLines = 300

    /// Formats the time of a log line.
    private static let logTimeFormatter: DateFormatter = {
        let formatter = DateFormatter()
        formatter.dateFormat = "HH:mm:ss.SSS"
        return formatter
    }()

    /// The Bluetooth name of the scale.
    let name: String

    /// The latest weight, or `nil` before the first reading.
    private(set) var weight: Weight?

    /// The latest timer reading, or `nil` before the first reading.
    private(set) var timer: ScaleTimer?

    /// The latest battery level in percent, or `nil` before the first reading.
    private(set) var battery: Int?

    /// The latest status, or `nil` before the scale has sent one.
    private(set) var status: ScaleStatus?

    /// The weight and timer intervals the screen offers, in seconds.
    static let intervalChoices: [TimeInterval] = [0.1, 0.2, 0.5, 1]

    /// The intervals last asked for. A new connection starts with the ones the app connects with.
    private(set) var intervals = ScanViewModel.eventIntervals

    /// Whether the scale disconnected by itself. The screen shows an alert and closes.
    var connectionWasLost = false

    /// The last command error, as text for the user.
    private(set) var errorMessage: String?

    /// The raw data log: the newest packets written to the scale and received from it.
    private(set) var log: [LoggedPacket] = []

    /// Whether the log is paused. A paused log ignores new packets, so that it can be read.
    var isLogPaused = false

    /// The number of packets logged so far, used to number the lines.
    @ObservationIgnored private var loggedPacketCount = 0

    /// The connected scale.
    @ObservationIgnored private let scale: AcaiaScale

    /// Creates the state for a connected scale.
    init(scale: AcaiaScale) {
        self.scale = scale
        name = scale.name
    }

    // MARK: - Reading

    // Each method below reads one stream until the stream ends or the task is cancelled. The
    // screen runs each one in its own `.task`, so they stop when the screen closes.

    /// Follows the weight.
    func observeWeight() async {
        for await weight in scale.weightUpdates {
            self.weight = weight
        }
    }

    /// Follows the timer.
    func observeTimer() async {
        for await timer in scale.timerUpdates {
            self.timer = timer
        }
    }

    /// Follows the battery level.
    func observeBattery() async {
        for await battery in scale.batteryUpdates {
            self.battery = battery
        }
    }

    /// Follows the status. The scale sends it by itself and after `requestStatus()`.
    func observeStatus() async {
        for await status in scale.statusUpdates {
            self.status = status
        }
    }

    /// Follows the connection state.
    func observeConnection() async {
        for await state in scale.connectionStates {
            if state == .disconnected(.connectionLost) {
                connectionWasLost = true
            }
        }
    }

    /// Follows the raw packets and adds them to the log.
    ///
    /// The stream starts with the recent packets, so the log also shows the connection sequence
    /// that ran before this screen opened.
    func observeRawPackets() async {
        for await packet in scale.rawPackets where !isLogPaused {
            loggedPacketCount += 1
            let line = LoggedPacket(
                id: loggedPacketCount,
                time: Self.logTimeFormatter.string(from: packet.timestamp),
                isSent: packet.direction == .sent,
                hex: packet.hexString
            )
            log = Array((log + [line]).suffix(Self.maxLogLines))
        }
    }

    /// Empties the log.
    func clearLog() {
        log = []
    }

    // MARK: - Commands

    /// Sets the current weight as zero.
    func tare() async {
        await perform { try await $0.tare() }
    }

    /// Starts the timer.
    func startTimer() async {
        await perform { try await $0.startTimer() }
    }

    /// Stops the timer.
    func stopTimer() async {
        await perform { try await $0.stopTimer() }
    }

    /// Returns the timer to zero.
    func resetTimer() async {
        await perform { try await $0.resetTimer() }
    }

    /// Asks the scale for its status. The answer arrives through `observeStatus()`.
    func requestStatus() async {
        await perform { try await $0.requestStatus() }
    }

    /// Asks the scale to report at other intervals. The scale does not confirm it: the rates
    /// of the weight and timer readings show the result.
    ///
    /// - Parameter intervals: The time between two reports of the weight, the timer, and the
    ///   battery level.
    func setIntervals(_ intervals: EventIntervals) async {
        await perform { try await $0.setEventIntervals(intervals) }
        self.intervals = intervals
    }

    /// Sends one command and keeps the error, if any, for the screen to show.
    private func perform(_ command: (AcaiaScale) async throws -> Void) async {
        do {
            try await command(scale)
            errorMessage = nil
        } catch {
            errorMessage = error.localizedDescription
        }
    }
}

// MARK: - Text for the screen

extension ScaleViewModel {
    /// The weight with the number of decimal places the scale reports, or a placeholder.
    var weightText: String {
        guard let weight else {
            return "—"
        }
        return weight.value.formatted(.number.precision(.fractionLength(weight.decimalPlaces)))
    }

    /// The unit of the weight.
    var unitText: String {
        weight?.unit == .ounces ? "oz" : "g"
    }

    /// The latest status: the battery level and, when the scale reports it, the unit.
    var statusText: String {
        guard let status else {
            return "Status: —"
        }
        let unit = status.unit.map { $0 == .ounces ? ", oz" : ", g" } ?? ""
        return "Status: battery \(status.batteryPercent) %\(unit)"
    }

    /// The elapsed time as minutes, seconds, and tenths, or a note that the scale has no timer.
    var timerText: String {
        guard scale.hasTimer else {
            return "No timer"
        }
        let tenths = Int(((timer?.elapsed ?? 0) * 10).rounded())
        return String(format: "%d:%02d.%d", tenths / 600, tenths / 10 % 60, tenths % 10)
    }

    /// Whether the start command has an effect now. Scales that do not report a timer state
    /// accept every command, and scales without a timer none.
    var canStartTimer: Bool {
        scale.hasTimer && (timer?.state == nil || timer?.state == .ready)
    }

    /// Whether the stop command has an effect now.
    var canStopTimer: Bool {
        scale.hasTimer && (timer?.state == nil || timer?.state == .running)
    }

    /// Whether the reset command has an effect now.
    var canResetTimer: Bool {
        scale.hasTimer && (timer?.state == nil || timer?.state == .stopped)
    }
}
