/// What a status message reports.
struct StatusReading: Equatable, Sendable {
    /// The battery level as a percentage.
    let batteryPercent: UInt8

    /// The unit the scale is set to, or `nil` when the model does not report it or the payload
    /// is too short to contain it.
    let unit: WeightUnit?
}

/// Decodes status messages (message type `08`). See section 6.5 of the Acaia Open Protocol.
///
/// The battery level is read on every model. The unit is read at the position section 7 gives
/// for the model. Every other byte of the message is reserved.
enum StatusMessage {
    /// The index of the byte that holds the battery level.
    private static let batteryIndex = 1

    /// The bits of that byte that hold the battery level. Bit 7 is reserved.
    private static let batteryMask: UInt8 = 0x7F

    /// The bits of the unit byte that hold the unit. Bit 7 is reserved.
    private static let unitMask: UInt8 = 0x7F

    /// The unit values that mean ounces. Every other value means grams.
    private static let ounceValues: Set<UInt8> = [1, 5]

    /// Encodes the shortest status payload that carries a battery level.
    ///
    /// The SDK never sends this payload to a scale. The simulated scale uses it to produce the
    /// messages a real scale sends.
    ///
    /// - Parameter batteryPercent: The battery level. Only bits 0 to 6 are kept.
    /// - Returns: The length byte followed by the battery byte.
    static func payload(batteryPercent: UInt8) -> [UInt8] {
        [UInt8(batteryIndex + 1), batteryPercent & batteryMask]
    }

    /// Reads the battery level from a status message.
    ///
    /// - Parameter payload: The payload of the message, beginning with its length byte.
    /// - Returns: The battery level as a percentage, or `nil` if the payload is too short to contain it.
    static func batteryPercent(in payload: [UInt8]) -> UInt8? {
        guard payload.count > batteryIndex else {
            return nil
        }
        return payload[batteryIndex] & batteryMask
    }

    /// Reads the unit from a status message.
    ///
    /// - Parameters:
    ///   - payload: The payload of the message, beginning with its length byte.
    ///   - index: The index of the unit byte for the model in use.
    /// - Returns: The unit, or `nil` if the payload is too short to contain it.
    static func unit(in payload: [UInt8], at index: Int) -> WeightUnit? {
        guard payload.indices.contains(index) else {
            return nil
        }
        return ounceValues.contains(payload[index] & unitMask) ? .ounces : .grams
    }

    /// Reads everything this SDK uses from a status message.
    ///
    /// - Parameters:
    ///   - payload: The payload of the message, beginning with its length byte.
    ///   - unitIndex: The index of the unit byte for the model in use, or `nil` when the model
    ///     does not report the unit.
    /// - Returns: The reading, or `nil` if the payload is too short to contain the battery level.
    static func reading(in payload: [UInt8], unitIndex: Int?) -> StatusReading? {
        guard let battery = batteryPercent(in: payload) else {
            return nil
        }
        return StatusReading(batteryPercent: battery, unit: unitIndex.flatMap { unit(in: payload, at: $0) })
    }
}
