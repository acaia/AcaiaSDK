import Testing

@testable import AcaiaSDK

/// One case of `protocol/vectors/commands.json`.
struct CommandCase: Decodable, Sendable, CustomTestStringConvertible {
    /// The name of the case, which is also the name of the command.
    let name: String

    /// The message type byte as a byte string.
    let type: String

    /// The payload bytes as a byte string.
    let payload: String

    /// The complete frame as a byte string.
    let frame: String

    /// The name shown for this case in test output.
    var testDescription: String { name }
}

@Suite("Command")
struct CommandTests {
    /// The command each vector name refers to.
    private static let commands: [String: Command] = [
        "heartbeat": .heartbeat,
        "identify": .identify,
        "notification_request": .notificationRequest,
        "notification_request_weight_0_5_s": .eventIntervals(weight: 5, battery: 2, timer: 5),
        "notification_request_timer_0_2_s": .eventIntervals(weight: 1, battery: 2, timer: 2),
        "notification_request_battery_60_s": .eventIntervals(weight: 1, battery: 6, timer: 5),
        "tare": .tare,
        "timer_start": .timer(.start),
        "timer_reset": .timer(.reset),
        "timer_stop": .timer(.stop),
        "timer_stop_counter_05": .timer(.stop, counter: 0x05),
        "timer_reset_counter_06": .timer(.reset, counter: 0x06),
        "timer_start_counter_ff": .timer(.start, counter: 0xFF),
        "status_request": .statusRequest,
    ]

    /// The vector file names every command the SDK can send, and nothing else.
    @Test("Vector file covers every command")
    func vectorFileCoversEveryCommand() throws {
        let cases: [CommandCase] = try Vectors.load("commands.json")
        #expect(Set(cases.map(\.name)) == Set(Self.commands.keys))
    }

    /// Every command encodes to the type, payload, and frame bytes in its vector.
    @Test("Encodes to the shared vectors", arguments: try Vectors.load("commands.json", as: CommandCase.self))
    func encodesToVector(_ vector: CommandCase) throws {
        let command = try #require(Self.commands[vector.name])
        let frame = command.frame
        #expect([frame.type] == (try Vectors.bytes(vector.type)))
        #expect(frame.payload == (try Vectors.bytes(vector.payload)))
        #expect(frame.bytes == (try Vectors.bytes(vector.frame)))
    }

    /// The standard intervals give the notification request of the connection sequence.
    @Test("Standard intervals equal the notification request")
    func standardIntervals() {
        #expect(Command.eventIntervals(.standard).frame == Command.notificationRequest.frame)
    }

    /// Seconds become the units of the protocol: tenths of a second for the weight and the
    /// timer, tens of seconds for the battery.
    @Test("Intervals in seconds become protocol units")
    func intervalsBecomeUnits() {
        let intervals = EventIntervals(weight: 0.1, timer: 0.2, battery: 20)
        #expect(Command.eventIntervals(intervals) == .eventIntervals(weight: 1, battery: 2, timer: 2))
        let slow = EventIntervals(weight: 0.5, timer: 1, battery: 60)
        #expect(Command.eventIntervals(slow) == .eventIntervals(weight: 5, battery: 6, timer: 10))
    }

    /// An interval is rounded to its unit and kept between 1 and 255 units.
    @Test("An interval is rounded and kept in range", arguments: [
        (0.1, 0.1, 1), (0.5, 0.1, 5), (0.26, 0.1, 3), (0.2, 0.1, 2), (25.5, 0.1, 255), (0.0, 0.1, 1), (-3.0, 0.1, 1),
        (0.04, 0.1, 1), (100.0, 0.1, 255), (.nan, 0.1, 1), (.infinity, 0.1, 255), (20.0, 10.0, 2), (4.0, 10.0, 1),
        (2_550.0, 10.0, 255), (9_999.0, 10.0, 255),
    ] as [(Double, Double, UInt8)])
    func intervalByte(_ seconds: Double, _ unit: Double, _ byte: UInt8) {
        #expect(Command.intervalByte(seconds: seconds, unit: unit) == byte)
    }

    /// No command is longer than one write at the default ATT MTU.
    @Test("Every command fits in 20 bytes")
    func everyCommandFitsInOneWrite() {
        for command in Self.commands.values {
            #expect(command.frame.bytes.count <= 20)
        }
    }
}
