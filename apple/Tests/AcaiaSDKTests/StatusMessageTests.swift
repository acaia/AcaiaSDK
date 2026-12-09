import Testing

@testable import AcaiaSDK

/// One case of `protocol/vectors/status.json`.
struct StatusCase: Decodable, Sendable, CustomTestStringConvertible {
    /// The name of the case, unique within the file.
    let name: String

    /// The payload of a type `08` message as a byte string.
    let payload: String

    /// The battery percentage, or `nil` when the payload is too short to contain it.
    let battery: UInt8?

    /// The index of the unit byte for the model in use. Absent when the model reports no unit.
    let unitOffset: Int?

    /// The unit, `g` or `oz`, or `nil` when the payload is too short to contain it.
    let unit: String?

    /// The names of the fields in the vector file.
    enum CodingKeys: String, CodingKey {
        /// The name of the case.
        case name

        /// The payload bytes.
        case payload

        /// The battery percentage.
        case battery

        /// The index of the unit byte.
        case unitOffset = "unit_offset"

        /// The unit.
        case unit
    }

    /// The name shown for this case in test output.
    var testDescription: String { name }
}

@Suite("StatusMessage")
struct StatusMessageTests {
    /// The vector file is present and not empty.
    @Test("Vector file is loaded")
    func vectorFileIsLoaded() throws {
        let cases: [StatusCase] = try Vectors.load("status.json")
        #expect(cases.count >= 3)
    }

    /// Every vector yields the expected battery percentage.
    @Test("Matches the shared vectors", arguments: try Vectors.load("status.json", as: StatusCase.self))
    func matchesVector(_ vector: StatusCase) throws {
        #expect(StatusMessage.batteryPercent(in: try Vectors.bytes(vector.payload)) == vector.battery)
    }

    /// Every vector that gives the position of the unit yields the expected unit, or none.
    @Test("Unit matches the shared vectors", arguments: try Vectors.load("status.json", as: StatusCase.self))
    func unitMatchesVector(_ vector: StatusCase) throws {
        guard let offset = vector.unitOffset else {
            return
        }
        let unit = StatusMessage.unit(in: try Vectors.bytes(vector.payload), at: offset)
        #expect(unit.map { $0 == .ounces ? "oz" : "g" } == vector.unit)
    }

    /// A reading holds the battery level and the unit at the position of the model.
    @Test("Reading holds the battery level and the unit")
    func readingHoldsBatteryAndUnit() {
        let payload: [UInt8] = [0x05, 0x5A, 0x05, 0x01, 0x02]
        #expect(StatusMessage.reading(in: payload, unitIndex: 2) == StatusReading(batteryPercent: 90, unit: .ounces))
        #expect(StatusMessage.reading(in: payload, unitIndex: 4) == StatusReading(batteryPercent: 90, unit: .grams))
        #expect(StatusMessage.reading(in: payload, unitIndex: nil) == StatusReading(batteryPercent: 90, unit: nil))
    }

    /// A payload without a battery byte gives no reading.
    @Test("Payload without a battery byte gives no reading")
    func shortPayloadGivesNoReading() {
        #expect(StatusMessage.reading(in: [0x01], unitIndex: 2) == nil)
    }

    /// An empty payload has no battery level.
    @Test("Empty payload has no battery level")
    func emptyPayload() {
        #expect(StatusMessage.batteryPercent(in: []) == nil)
    }

    /// A payload that ends before the unit byte has no unit.
    @Test("Short payload has no unit")
    func shortPayloadHasNoUnit() {
        #expect(StatusMessage.unit(in: [0x02, 0x5A], at: 2) == nil)
    }
}
