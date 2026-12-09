import Foundation

/// The unit of a weight reading.
enum WeightUnit: Equatable, Sendable {
    /// Grams.
    case grams

    /// Ounces.
    case ounces
}

/// The state of the scale's timer.
enum TimerState: UInt8, Equatable, Sendable {
    /// The timer is at zero and not counting.
    case ready = 0x00

    /// The timer is counting.
    case running = 0x01

    /// The timer is not counting and keeps its value.
    case stopped = 0x02
}

/// The length in bytes of the timer item, which depends on the scale model.
enum TimerItemLength: Int, Equatable, Sendable {
    /// Minutes, seconds, and tenths.
    case withoutState = 3

    /// Minutes, seconds, tenths, and the timer state.
    case withState = 4
}

/// A weight item from an event message. See section 6.2 of the Acaia Open Protocol.
struct WeightReading: Equatable, Sendable {
    /// The largest number of decimal places a valid weight item can have.
    static let maxDecimalPlaces: UInt8 = 5

    /// The number of decimal places from which a reading is in ounces.
    private static let ouncesDecimalPlaces: UInt8 = 3

    /// The unsigned integer value the scale sent.
    let rawValue: UInt32

    /// The number of decimal places in `rawValue`.
    let decimalPlaces: UInt8

    /// Whether the weight has settled.
    let isStable: Bool

    /// Whether the weight is below zero.
    let isNegative: Bool

    /// The unit, which the scale indicates through the number of decimal places.
    var unit: WeightUnit {
        decimalPlaces >= Self.ouncesDecimalPlaces ? .ounces : .grams
    }

    /// The signed weight in `unit`. A zero weight is never negative.
    var value: Decimal {
        let sign: FloatingPointSign = isNegative && rawValue != 0 ? .minus : .plus
        return Decimal(sign: sign, exponent: -Int(decimalPlaces), significand: Decimal(rawValue))
    }

    /// The decimal places of a weight in grams on Cinco and Pyxis.
    private static let statusGramsDecimalPlaces: UInt8 = 2

    /// The decimal places of a weight in ounces on Cinco and Pyxis.
    private static let statusOuncesDecimalPlaces: UInt8 = 4

    /// Returns this reading with the decimal places that Cinco and Pyxis use for a unit.
    ///
    /// These two models send a wrong number of decimal places in the weight item. The unit in
    /// their status message gives the right one. See section 6.7 of the Acaia Open Protocol.
    ///
    /// - Parameter statusUnit: The unit from the last status message.
    func withDecimalPlaces(for statusUnit: WeightUnit) -> WeightReading {
        let places = statusUnit == .ounces ? Self.statusOuncesDecimalPlaces : Self.statusGramsDecimalPlaces
        return WeightReading(rawValue: rawValue, decimalPlaces: places, isStable: isStable, isNegative: isNegative)
    }
}

/// A timer item from an event message. See section 6.3 of the Acaia Open Protocol.
struct TimerReading: Equatable, Sendable {
    /// Whole minutes elapsed.
    let minutes: UInt8

    /// Seconds elapsed within the current minute.
    let seconds: UInt8

    /// Tenths of a second elapsed within the current second.
    let tenths: UInt8

    /// The timer state. `nil` when the scale model sends no state byte, and also when the state
    /// byte holds a value this SDK does not know.
    let state: TimerState?

    /// The elapsed time in tenths of a second.
    var elapsedTenths: Int {
        (Int(minutes) * 60 + Int(seconds)) * 10 + Int(tenths)
    }

    /// A timer at zero in the ready state.
    static let zero = TimerReading(minutes: 0, seconds: 0, tenths: 0, state: .ready)

    /// Returns this reading with another state.
    func with(state: TimerState?) -> TimerReading {
        TimerReading(minutes: minutes, seconds: seconds, tenths: tenths, state: state)
    }
}

/// One item of an event message.
enum EventItem: Equatable, Sendable {
    /// The current weight.
    case weight(WeightReading)

    /// The battery level as a percentage.
    case battery(percent: UInt8)

    /// The current timer value.
    case timer(TimerReading)
}

/// Decodes event messages (message type `0C`). See section 6.1 of the Acaia Open Protocol.
enum EventMessage {
    /// The item ids this SDK understands.
    private enum ItemID: UInt8 {
        /// A weight item.
        case weight = 0x05

        /// A battery item.
        case battery = 0x06

        /// A timer item.
        case timer = 0x07

        /// A key item. It carries nothing this SDK reports, and other items can follow it.
        case key = 0x08

        /// An acknowledgement item. It carries nothing this SDK reports, and other items can
        /// follow it.
        case acknowledgement = 0x0B
    }

    /// The layout of the data of a weight item.
    private enum WeightLayout {
        /// The length of the data.
        static let length = 6

        /// The bytes that hold the unsigned little-endian value.
        static let value = 0..<4

        /// The index of the decimal-places byte.
        static let decimalPlaces = 4

        /// The index of the flags byte.
        static let flags = 5

        /// The flag bit that is set while the weight is still changing.
        static let changingFlag: UInt8 = 0x01

        /// The flag bit that is set when the weight is negative.
        static let negativeFlag: UInt8 = 0x02
    }

    /// The layout of the data of a timer item.
    private enum TimerLayout {
        /// The index of the minutes byte.
        static let minutes = 0

        /// The index of the seconds byte.
        static let seconds = 1

        /// The index of the tenths byte.
        static let tenths = 2

        /// The index of the state byte, present only in the longer form of the item.
        static let state = 3
    }

    /// The data length of the battery item.
    private static let batteryLength = 1

    /// The data length of the key item.
    private static let keyLength = 1

    /// The data length of the acknowledgement item.
    private static let acknowledgementLength = 2

    /// Reads the items of an event message.
    ///
    /// Key and acknowledgement items are passed over, because the items after them can hold a
    /// weight or a timer value. Reading stops at the first item whose id is not understood, whose
    /// data is incomplete, or whose content is not valid. The items before it are returned.
    ///
    /// - Parameters:
    ///   - payload: The payload of the message, beginning with its length byte.
    ///   - timerLength: The length of the timer item for the connected scale model.
    /// - Returns: The items in the order they appear.
    static func items(in payload: [UInt8], timerLength: TimerItemLength) -> [EventItem] {
        guard let length = payload.first else {
            return []
        }
        var remaining = payload.prefix(Int(length)).dropFirst()
        var items: [EventItem] = []
        while let id = remaining.first.flatMap(ItemID.init(rawValue:)) {
            let size = dataLength(of: id, timerLength: timerLength)
            let data = remaining.dropFirst().prefix(size)
            guard data.count == size, let readings = readings(id, Array(data)) else {
                break
            }
            items += readings
            remaining = remaining.dropFirst(1 + size)
        }
        return items
    }

    /// Encodes items as the payload of an event message, including the leading length byte.
    ///
    /// The SDK never sends this payload to a scale. The simulated scale uses it to produce the
    /// messages a real scale sends.
    ///
    /// - Parameter items: The items, in order. Reserved flag bits are written as zero.
    /// - Returns: The payload. The length byte saturates at 255.
    static func payload(of items: [EventItem]) -> [UInt8] {
        let body = items.flatMap(bytes(of:))
        return [UInt8(clamping: body.count + 1)] + body
    }

    /// Encodes one item as its id byte followed by its data.
    private static func bytes(of item: EventItem) -> [UInt8] {
        switch item {
        case .weight(let reading):
            let value = WeightLayout.value.map { UInt8(truncatingIfNeeded: reading.rawValue >> (8 * UInt32($0))) }
            let flags = (reading.isStable ? 0 : WeightLayout.changingFlag)
                | (reading.isNegative ? WeightLayout.negativeFlag : 0)
            return [ItemID.weight.rawValue] + value + [reading.decimalPlaces, flags]
        case .battery(let percent):
            return [ItemID.battery.rawValue, percent]
        case .timer(let reading):
            let state = reading.state.map { [$0.rawValue] } ?? []
            return [ItemID.timer.rawValue, reading.minutes, reading.seconds, reading.tenths] + state
        }
    }

    /// The data length of an item.
    private static func dataLength(of id: ItemID, timerLength: TimerItemLength) -> Int {
        switch id {
        case .weight: WeightLayout.length
        case .battery: batteryLength
        case .timer: timerLength.rawValue
        case .key: keyLength
        case .acknowledgement: acknowledgementLength
        }
    }

    /// Decodes one item from data of the correct length.
    ///
    /// - Returns: What the item reports, which is nothing for a key or an acknowledgement item,
    ///   or `nil` if the content of the item is not valid.
    private static func readings(_ id: ItemID, _ data: [UInt8]) -> [EventItem]? {
        switch id {
        case .weight:
            weight(data).map { [.weight($0)] }
        case .battery:
            [.battery(percent: data[0])]
        case .timer:
            [.timer(TimerReading(
                minutes: data[TimerLayout.minutes],
                seconds: data[TimerLayout.seconds],
                tenths: data[TimerLayout.tenths],
                state: data.count > TimerLayout.state ? TimerState(rawValue: data[TimerLayout.state]) : nil
            ))]
        case .key, .acknowledgement:
            []
        }
    }

    /// Decodes the data of a weight item, or returns `nil` if it has too many decimal places.
    private static func weight(_ data: [UInt8]) -> WeightReading? {
        let decimalPlaces = data[WeightLayout.decimalPlaces]
        guard decimalPlaces <= WeightReading.maxDecimalPlaces else {
            return nil
        }
        let rawValue = data[WeightLayout.value].reversed().reduce(UInt32(0)) { $0 << 8 | UInt32($1) }
        let flags = data[WeightLayout.flags]
        return WeightReading(
            rawValue: rawValue,
            decimalPlaces: decimalPlaces,
            isStable: flags & WeightLayout.changingFlag == 0,
            isNegative: flags & WeightLayout.negativeFlag != 0
        )
    }
}
