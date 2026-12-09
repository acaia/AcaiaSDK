import Testing

@testable import AcaiaSDK

/// One case of `protocol/vectors/checksum.json`.
struct ChecksumCase: Decodable, Sendable, CustomTestStringConvertible {
    /// The name of the case, unique within the file.
    let name: String

    /// The payload bytes as a byte string.
    let payload: String

    /// The expected checksum bytes as a byte string.
    let checksum: String

    /// The name shown for this case in test output.
    var testDescription: String { name }
}

@Suite("Checksum")
struct ChecksumTests {
    /// The vector file is present and not empty, so the parameterised test below cannot pass by running no cases.
    @Test("Vector file is loaded")
    func vectorFileIsLoaded() throws {
        let cases: [ChecksumCase] = try Vectors.load("checksum.json")
        #expect(cases.count >= 10)
    }

    /// Every vector produces the expected checksum bytes.
    @Test("Matches the shared vectors", arguments: try Vectors.load("checksum.json", as: ChecksumCase.self))
    func matchesVector(_ vector: ChecksumCase) throws {
        let payload = try Vectors.bytes(vector.payload)
        let expected = try Vectors.bytes(vector.checksum)
        #expect(Checksum(of: payload).bytes == expected)
    }
}
