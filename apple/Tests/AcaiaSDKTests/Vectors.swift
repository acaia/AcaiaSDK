import Foundation

/// Errors raised while loading the shared test vectors.
enum VectorError: Error, Equatable {
    /// The vector file does not exist. The tests locate it relative to their own source file, so
    /// they must run from a checkout of the repository.
    case fileNotFound(String)


    /// The vector file declares a schema version this loader does not understand.
    case unsupportedSchema(Int)

    /// A byte string contains a token that is not two hexadecimal digits.
    case invalidHex(String)
}

/// Loads the shared test vectors in `protocol/vectors`.
///
/// The files are described in `protocol/vectors/README.md`.
enum Vectors {
    /// The schema version this loader understands.
    static let supportedSchema = 1

    /// The top-level object of a vector file.
    private struct File<Case: Decodable>: Decodable {
        /// The schema version of the file.
        let schema: Int

        /// The test cases in the file.
        let cases: [Case]
    }

    /// The `protocol/vectors` directory, located relative to this source file.
    private static var directory: URL {
        URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent() // apple/Tests/AcaiaSDKTests
            .deletingLastPathComponent() // apple/Tests
            .deletingLastPathComponent() // apple
            .deletingLastPathComponent() // repository root
            .appendingPathComponent("protocol/vectors", isDirectory: true)
    }

    /// Loads the cases of one vector file.
    ///
    /// - Parameters:
    ///   - name: The file name, for example `checksum.json`.
    ///   - type: The type each case decodes to.
    /// - Returns: The cases in file order.
    /// - Throws: An error if the file cannot be read or decoded, or
    ///   `VectorError.unsupportedSchema` if its schema version is not supported.
    static func load<Case: Decodable>(_ name: String, as type: Case.Type = Case.self) throws -> [Case] {
        let url = directory.appendingPathComponent(name)
        guard FileManager.default.fileExists(atPath: url.path) else {
            throw VectorError.fileNotFound(url.path)
        }
        let data = try Data(contentsOf: url)
        let file = try JSONDecoder().decode(File<Case>.self, from: data)
        guard file.schema == supportedSchema else {
            throw VectorError.unsupportedSchema(file.schema)
        }
        return file.cases
    }

    /// Parses a byte string such as `EF DD 00` into bytes.
    ///
    /// - Parameter hex: Two-digit hexadecimal bytes separated by single spaces. May be empty.
    /// - Throws: `VectorError.invalidHex` if a token is not two hexadecimal digits.
    static func bytes(_ hex: String) throws -> [UInt8] {
        try hex.split(separator: " ").map { token in
            guard token.count == 2, let byte = UInt8(token, radix: 16) else {
                throw VectorError.invalidHex(String(token))
            }
            return byte
        }
    }
}
