import Testing

@testable import AcaiaSDK

/// One case of `protocol/vectors/models.json`.
struct ModelCase: Decodable, Sendable, CustomTestStringConvertible {
    /// An advertised Bluetooth name.
    let name: String

    /// The model the name identifies, in lowercase, or `nil`.
    let model: String?

    /// Whether the scale needs the heartbeat command.
    let heartbeat: Bool

    /// Whether the application sends timer commands to the scale.
    let timer: Bool

    /// The name shown for this case in test output.
    var testDescription: String { "\"\(name)\"" }
}

@Suite("ScaleModel")
struct ScaleModelTests {
    /// The vector file is present and not empty.
    @Test("Vector file is loaded")
    func vectorFileIsLoaded() throws {
        let cases: [ModelCase] = try Vectors.load("models.json")
        #expect(cases.count >= 9)
    }

    /// Every advertised name identifies the expected model, or none.
    @Test("Matches the shared vectors", arguments: try Vectors.load("models.json", as: ModelCase.self))
    func matchesVector(_ vector: ModelCase) {
        #expect(ScaleModel(advertisedName: vector.name)?.rawValue == vector.model)
    }

    /// Only names that begin with `PROCHBT` call for the heartbeat.
    @Test("Heartbeat matches the shared vectors", arguments: try Vectors.load("models.json", as: ModelCase.self))
    func heartbeatMatchesVector(_ vector: ModelCase) {
        #expect(ScaleModel.needsHeartbeat(advertisedName: vector.name) == vector.heartbeat)
    }

    /// Only a scale with a timer gets timer commands. A name that identifies no scale gets none.
    @Test("Timer matches the shared vectors", arguments: try Vectors.load("models.json", as: ModelCase.self))
    func timerMatchesVector(_ vector: ModelCase) {
        #expect((ScaleModel(advertisedName: vector.name)?.hasTimer ?? false) == vector.timer)
    }

    /// Onyx sends a timer item with a state byte.
    @Test("Onyx timer item has a state byte")
    func onyxTimerItemLength() {
        #expect(ScaleModel.onyx.timerItemLength == .withState)
    }

    /// Every model other than Onyx sends a timer item without a state byte.
    @Test("Timer item has no state byte", arguments: ScaleModel.allCases.filter { $0 != .onyx })
    func timerItemWithoutState(_ model: ScaleModel) {
        #expect(model.timerItemLength == .withoutState)
    }

    /// The table holds exactly the models of section 7.
    @Test("Supports the models of the protocol")
    func supportedModels() {
        let expected: Set = [
            "cinco", "cosmo", "lunar", "onyx", "other", "pearl", "pearl_or_lunar", "pearl_s", "pyxis", "pyxis_2", "umbra",
        ]
        #expect(Set(ScaleModel.allCases.map(\.rawValue)) == expected)
    }

    /// Only Cinco and Pyxis take the decimal places of a weight from the status message.
    @Test("Cinco and Pyxis read the decimal places from the status message")
    func decimalPlacesFromStatus() {
        #expect(ScaleModel.allCases.filter(\.readsDecimalPlacesFromStatus) == [.cinco, .pyxis])
    }

    /// The status message holds the unit at byte 2, at byte 4, or not at all, by model.
    @Test("Position of the unit in the status message")
    func statusUnitIndex() {
        let atByteFour: Set<ScaleModel> = [.cosmo, .other, .pyxis2, .umbra]
        #expect(ScaleModel.onyx.statusUnitIndex == nil)
        for model in ScaleModel.allCases where model != .onyx {
            #expect(model.statusUnitIndex == (atByteFour.contains(model) ? 4 : 2))
        }
    }

    /// Every model declares non-empty, uppercase name prefixes, and no two models share one.
    @Test("Every model has name prefixes")
    func everyModelHasPrefixes() {
        let prefixes = ScaleModel.allCases.flatMap(\.namePrefixes)
        #expect(Set(prefixes).count == prefixes.count)
        for model in ScaleModel.allCases {
            #expect(!model.namePrefixes.isEmpty)
            #expect(model.namePrefixes.allSatisfy { !$0.isEmpty && $0 == $0.uppercased() })
        }
    }
}
