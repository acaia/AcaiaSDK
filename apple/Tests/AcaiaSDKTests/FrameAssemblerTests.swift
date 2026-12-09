import Testing

@testable import AcaiaSDK

/// One entry of `results` in `protocol/vectors/frames.json`: a frame or an error.
struct FrameResultCase: Decodable, Sendable {
    /// The message type byte of a frame, as a byte string.
    let type: String?

    /// The payload bytes of a frame, as a byte string.
    let payload: String?

    /// The error name: `checksum` or `length`.
    let error: String?

    /// The assembler output this entry describes.
    func output() throws -> FrameAssembler.Output {
        switch error {
        case "checksum": return .failure(.checksumMismatch)
        case "length": return .failure(.invalidLength)
        case .some(let other): throw VectorError.invalidHex(other)
        case .none: break
        }
        let typeBytes = try Vectors.bytes(type ?? "")
        let type = try #require(typeBytes.first)
        return .frame(Frame(type: type, payload: try Vectors.bytes(payload ?? "")))
    }
}

/// One case of `protocol/vectors/frames.json`.
struct FrameStreamCase: Decodable, Sendable, CustomTestStringConvertible {
    /// The name of the case, unique within the file.
    let name: String

    /// The notification values, in arrival order, as byte strings.
    let chunks: [String]

    /// What the receiver must report, in order.
    let results: [FrameResultCase]

    /// The name shown for this case in test output.
    var testDescription: String { name }
}

@Suite("FrameAssembler")
struct FrameAssemblerTests {
    /// Feeds chunks to a new assembler and collects everything it reports.
    private func outputs(feeding chunks: [[UInt8]]) -> [FrameAssembler.Output] {
        chunks.reduce(into: (assembler: FrameAssembler(), outputs: [FrameAssembler.Output]())) { state, chunk in
            let step = state.assembler.feeding(chunk)
            state = (step.assembler, state.outputs + step.outputs)
        }.outputs
    }

    /// The vector file is present and not empty.
    @Test("Vector file is loaded")
    func vectorFileIsLoaded() throws {
        let cases: [FrameStreamCase] = try Vectors.load("frames.json")
        #expect(cases.count >= 13)
    }

    /// Every vector produces the expected frames and errors, in order.
    @Test("Matches the shared vectors", arguments: try Vectors.load("frames.json", as: FrameStreamCase.self))
    func matchesVector(_ vector: FrameStreamCase) throws {
        let chunks = try vector.chunks.map(Vectors.bytes)
        let expected = try vector.results.map { try $0.output() }
        #expect(outputs(feeding: chunks) == expected)
    }

    /// The same bytes produce the same result however they are split into chunks.
    @Test("Chunk boundaries do not change the result", arguments: try Vectors.load("frames.json", as: FrameStreamCase.self))
    func chunkBoundariesDoNotMatter(_ vector: FrameStreamCase) throws {
        let stream = try vector.chunks.flatMap(Vectors.bytes)
        let expected = try vector.results.map { try $0.output() }
        #expect(outputs(feeding: [stream]) == expected)
        #expect(outputs(feeding: stream.map { [$0] }) == expected)
    }

    /// Feeding returns a new assembler and leaves the original unchanged.
    @Test("Feeding does not change the original assembler")
    func feedingIsNonMutating() {
        let empty = FrameAssembler()
        let partial = empty.feeding([0xEF, 0xDD, 0x0C, 0x01]).assembler
        #expect(empty.feeding([0x01, 0x00]).outputs.isEmpty)
        #expect(partial.feeding([0x01, 0x00]).outputs == [.frame(Frame(type: 0x0C, payload: [0x01]))])
    }

    /// Bytes that never form a frame do not accumulate without bound.
    @Test("Buffer stays bounded on noise")
    func bufferStaysBounded() {
        let noise = [UInt8](repeating: 0x55, count: 10_000)
        #expect(FrameAssembler().feeding(noise).assembler.bufferedByteCount == 0)
    }

    /// A header followed by the largest length byte makes the assembler wait, but never for more than one frame.
    @Test("Buffer stays bounded while waiting for a frame")
    func bufferStaysBoundedWhileWaiting() {
        let largestFrame = Frame.overhead + Int(UInt8.max)
        let falseHeader: [UInt8] = [0xEF, 0xDD, 0x0C, 0xFF]
        let stream = falseHeader + [UInt8](repeating: 0x55, count: 10_000)
        let final = stream.reduce(into: (assembler: FrameAssembler(), largest: 0)) { state, byte in
            let next = state.assembler.feeding([byte]).assembler
            state = (next, max(state.largest, next.bufferedByteCount))
        }
        #expect(final.largest < largestFrame)
        #expect(final.assembler.bufferedByteCount == 0)
    }
}
