/// A scale model the SDK supports. See section 7 of the Acaia Open Protocol.
enum ScaleModel: String, CaseIterable, Equatable, Sendable {
    /// Cinco.
    case cinco

    /// Cosmo.
    case cosmo

    /// Lunar.
    case lunar

    /// Onyx.
    case onyx

    /// A scale of the same family as Umbra whose name does not give its model.
    case other

    /// Pearl.
    case pearl

    /// A Pearl or a Lunar. The name does not say which.
    case pearlOrLunar = "pearl_or_lunar"

    /// Pearl S.
    case pearlS = "pearl_s"

    /// Pyxis.
    case pyxis

    /// Pyxis2.
    case pyxis2 = "pyxis_2"

    /// Umbra and Umbra Duo.
    case umbra

    /// The prefixes of the Bluetooth names this model advertises, in uppercase.
    ///
    /// Some prefixes begin with another one: `PEARLS` with `PEARL`, and `ACAIAS-P` with
    /// `ACAIAS`. The longest matching prefix identifies the model.
    var namePrefixes: [String] {
        switch self {
        case .cinco: ["CINCO"]
        case .cosmo: ["COSMO"]
        case .lunar: ["LUNAR-", "ACAIAL"]
        case .onyx: ["ACAIAM-O"]
        case .other: ["ACAIAS"]
        case .pearl: ["PEARL", "ACAIAP"]
        case .pearlOrLunar: ["INFOS", "PROCHBT"]
        case .pearlS: ["PEARLS"]
        case .pyxis: ["PYXIS"]
        case .pyxis2: ["ACAIAS-P"]
        case .umbra: ["UMBRA"]
        }
    }

    /// The length of the timer item this model sends.
    var timerItemLength: TimerItemLength {
        self == .onyx ? .withState : .withoutState
    }

    /// Whether this model sends a timer message when its timer changes on the scale itself.
    /// See section 6.8 of the Acaia Open Protocol.
    var sendsTimerMessages: Bool {
        self == .pyxis2
    }

    /// Whether this model has a timer. Umbra and Umbra Duo have none and must not receive timer
    /// commands. A scale whose name does not give its model is treated as Umbra. See sections 5.5
    /// and 7 of the Acaia Open Protocol.
    var hasTimer: Bool {
        self != .umbra && self != .other
    }

    /// Whether the decimal places of a weight come from the unit in the status message instead
    /// of the weight item. See section 6.7 of the Acaia Open Protocol.
    var readsDecimalPlacesFromStatus: Bool {
        self == .cinco || self == .pyxis
    }

    /// The index of the unit byte in the status message of most models.
    private static let standardStatusUnitIndex = 2

    /// The index of the unit byte in the status message of Cosmo, Pyxis2, and Umbra.
    private static let umbraFamilyStatusUnitIndex = 4

    /// The index of the byte of the status message that holds the unit, or `nil` when the model
    /// does not report the unit there. See section 6.5 of the Acaia Open Protocol.
    var statusUnitIndex: Int? {
        switch self {
        case .onyx: nil
        case .cosmo, .other, .pyxis2, .umbra: Self.umbraFamilyStatusUnitIndex
        case .cinco, .lunar, .pearl, .pearlOrLunar, .pearlS, .pyxis: Self.standardStatusUnitIndex
        }
    }

    /// Identifies a model from an advertised Bluetooth name.
    ///
    /// The name must begin with one of the model's prefixes. The case of ASCII letters is ignored,
    /// and the name is not trimmed. When more than one prefix matches, the longest one wins.
    ///
    /// - Parameter advertisedName: The local name from the scale's advertisement.
    init?(advertisedName: String) {
        guard let match = Self.match(advertisedName) else {
            return nil
        }
        self = match.model
    }

    /// The name prefix of the scales that get the heartbeat command: the original Pearl, and a
    /// Lunar that advertises the same prefix.
    private static let heartbeatNamePrefix = "PROCHBT"

    /// Whether a scale gets the heartbeat command. See section 5.1 of the Acaia Open Protocol.
    ///
    /// Only the original Pearl needs it. A Lunar can advertise the same prefix and gets it too,
    /// because the name does not tell the two apart. The name decides, not the model: the prefix
    /// identifies the same model as a prefix whose scales get no heartbeat.
    ///
    /// - Parameter advertisedName: The local name from the scale's advertisement.
    /// - Returns: `true` when the name is that of a supported scale and begins with `PROCHBT`.
    static func needsHeartbeat(advertisedName: String) -> Bool {
        match(advertisedName)?.prefix == heartbeatNamePrefix
    }

    /// Finds the longest prefix that begins a name, and its model.
    ///
    /// - Parameter advertisedName: The local name from the scale's advertisement.
    /// - Returns: The model and the prefix, or `nil` when no prefix matches.
    private static func match(_ advertisedName: String) -> (model: ScaleModel, prefix: String)? {
        let name = advertisedName.utf8.map(asciiUppercased)
        return allCases
            .flatMap { model in model.namePrefixes.map { (model: model, prefix: $0) } }
            .filter { name.starts(with: $0.prefix.utf8) }
            .max { $0.prefix.utf8.count < $1.prefix.utf8.count }
    }

    /// The difference between an ASCII lowercase letter and its uppercase form.
    private static let asciiCaseOffset: UInt8 = 0x20

    /// Converts an ASCII lowercase letter to uppercase and returns every other byte unchanged.
    ///
    /// Comparing bytes keeps the match independent of locale and of how Unicode groups characters.
    private static func asciiUppercased(_ byte: UInt8) -> UInt8 {
        (UInt8(ascii: "a")...UInt8(ascii: "z")).contains(byte) ? byte - asciiCaseOffset : byte
    }
}
