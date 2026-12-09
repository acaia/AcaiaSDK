import Foundation
import Testing

@testable import AcaiaSDK

/// One entry of `items` in `protocol/vectors/events.json`.
struct EventItemCase: Decodable, Sendable {
    /// The item kind: `weight`, `timer`, or `battery`.
    let kind: String

    /// Weight: the signed weight as a decimal string.
    let value: String?

    /// Weight: the unsigned integer value.
    let raw: UInt32?

    /// Weight: the number of decimal places.
    let decimals: UInt8?

    /// Weight: `g` or `oz`.
    let unit: String?

    /// Weight: whether the weight is stable.
    let stable: Bool?

    /// Weight: whether the weight is negative.
    let negative: Bool?

    /// Timer: minutes.
    let minutes: UInt8?

    /// Timer: seconds.
    let seconds: UInt8?

    /// Timer: tenths of a second.
    let tenths: UInt8?

    /// Timer: `ready`, `running`, or `stopped`, or `nil` when the item has no state byte.
    let state: String?

    /// Battery: the percentage.
    let percent: UInt8?
}

/// One case of `protocol/vectors/events.json`.
struct EventCase: Decodable, Sendable, CustomTestStringConvertible {
    /// The name of the case, unique within the file.
    let name: String

    /// The payload of a type `0C` message as a byte string.
    let payload: String

    /// The length in bytes of the timer item: 3 or 4.
    let timerLength: Int

    /// The items the payload contains, in order.
    let items: [EventItemCase]

    /// The name shown for this case in test output.
    var testDescription: String { name }

    /// Maps the snake-case key of the vector file to `timerLength`.
    private enum CodingKeys: String, CodingKey {
        case name, payload, items
        case timerLength = "timer_length"
    }
}

@Suite("EventMessage")
struct EventMessageTests {
    /// The names the vectors use for timer states.
    private static let stateNames: [TimerState: String] = [.ready: "ready", .running: "running", .stopped: "stopped"]

    /// The names the vectors use for weight units.
    private static let unitNames: [WeightUnit: String] = [.grams: "g", .ounces: "oz"]

    /// Checks one decoded item against its vector entry.
    private func expectMatch(_ item: EventItem, _ expected: EventItemCase) {
        switch item {
        case .weight(let weight):
            #expect(expected.kind == "weight")
            #expect(weight.rawValue == expected.raw)
            #expect(weight.decimalPlaces == expected.decimals)
            #expect(weight.isStable == expected.stable)
            #expect(weight.isNegative == expected.negative)
            #expect(Self.unitNames[weight.unit] == expected.unit)
            #expect(weight.value == expected.value.flatMap { Decimal(string: $0) })
        case .timer(let timer):
            #expect(expected.kind == "timer")
            #expect(timer.minutes == expected.minutes)
            #expect(timer.seconds == expected.seconds)
            #expect(timer.tenths == expected.tenths)
            #expect(timer.state.flatMap { Self.stateNames[$0] } == expected.state)
        case .battery(let percent):
            #expect(expected.kind == "battery")
            #expect(percent == expected.percent)
        }
    }

    /// The vector file is present and not empty.
    @Test("Vector file is loaded")
    func vectorFileIsLoaded() throws {
        let cases: [EventCase] = try Vectors.load("events.json")
        #expect(cases.count >= 18)
    }

    /// Every vector decodes to the expected items, in order.
    @Test("Matches the shared vectors", arguments: try Vectors.load("events.json", as: EventCase.self))
    func matchesVector(_ vector: EventCase) throws {
        let timerLength = try #require(TimerItemLength(rawValue: vector.timerLength))
        let items = EventMessage.items(in: try Vectors.bytes(vector.payload), timerLength: timerLength)
        try #require(items.count == vector.items.count)
        for (item, expected) in zip(items, vector.items) {
            expectMatch(item, expected)
        }
    }

    /// The elapsed time combines minutes, seconds, and tenths.
    @Test("Timer reading reports elapsed tenths")
    func timerElapsedTenths() {
        let reading = TimerReading(minutes: 1, seconds: 2, tenths: 3, state: .running)
        #expect(reading.elapsedTenths == 623)
    }

    /// A state byte outside the documented values is reported as no state.
    @Test("Unknown timer state decodes as nil")
    func unknownTimerState() {
        let items = EventMessage.items(in: [0x06, 0x07, 0x00, 0x01, 0x02, 0x09], timerLength: .withState)
        #expect(items == [.timer(TimerReading(minutes: 0, seconds: 1, tenths: 2, state: nil))])
    }

    /// An empty payload and a zero-weight negative flag do not crash or produce a negative zero.
    @Test("Degenerate payloads")
    func degeneratePayloads() {
        #expect(EventMessage.items(in: [], timerLength: .withState).isEmpty)
        let items = EventMessage.items(in: [0x08, 0x05, 0x00, 0x00, 0x00, 0x00, 0x01, 0x02], timerLength: .withState)
        guard case .weight(let weight)? = items.first else {
            Issue.record("expected a weight item")
            return
        }
        #expect(weight.value == 0)
        #expect(weight.value.sign == .plus)
    }

    /// A weight item with more decimal places than the protocol allows is dropped, not reported as zero.
    @Test("Weight with too many decimal places is dropped", arguments: [UInt8(6), 38, 128, 129, 255])
    func tooManyDecimalPlaces(_ decimalPlaces: UInt8) {
        let payload: [UInt8] = [0x08, 0x05, 0xE7, 0x03, 0x00, 0x00, decimalPlaces, 0x00]
        #expect(EventMessage.items(in: payload, timerLength: .withState).isEmpty)
    }

    /// The largest value at the largest allowed number of decimal places is exact.
    @Test("Largest weight value is exact")
    func largestWeightValue() {
        let reading = WeightReading(
            rawValue: .max,
            decimalPlaces: WeightReading.maxDecimalPlaces,
            isStable: true,
            isNegative: true
        )
        #expect(reading.value == Decimal(string: "-42949.67295"))
    }
}
