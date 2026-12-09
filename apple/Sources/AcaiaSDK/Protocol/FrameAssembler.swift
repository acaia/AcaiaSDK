/// Finds frames in the stream of bytes a scale sends.
///
/// A frame can span several notifications, and one notification can hold several frames, so the
/// assembler keeps the bytes that do not yet form a complete frame. It is a value: `feeding(_:)`
/// returns a new assembler and leaves the original unchanged.
///
/// See section 3.2 of the Acaia Open Protocol.
struct FrameAssembler: Equatable, Sendable {
    /// Why a candidate frame was rejected.
    enum Failure: Error, Equatable, Sendable {
        /// The checksum bytes do not match the payload.
        case checksumMismatch

        /// The length byte is zero.
        case invalidLength
    }

    /// One thing the assembler reports: a valid frame, or a rejected one.
    enum Output: Equatable, Sendable {
        /// A frame whose checksum is valid.
        case frame(Frame)

        /// A candidate frame that was rejected.
        case failure(Failure)
    }

    /// The outcome of examining the buffered bytes once.
    private enum Step {
        /// More bytes are needed. The associated bytes must be kept.
        case wait(ArraySlice<UInt8>)

        /// Examination continues from the associated bytes, after reporting the output, if any.
        case advance(ArraySlice<UInt8>, Output?)
    }

    /// Bytes received so far that do not yet form a complete frame.
    private let buffer: [UInt8]

    /// The number of bytes held while waiting for the rest of a frame.
    var bufferedByteCount: Int { buffer.count }

    /// Creates an assembler with an empty buffer.
    init() {
        buffer = []
    }

    /// Creates an assembler that holds bytes left over from earlier input.
    private init(buffer: [UInt8]) {
        self.buffer = buffer
    }

    /// Adds received bytes and reports every frame they complete.
    ///
    /// - Parameter bytes: The value of one notification, or any other piece of the byte stream.
    /// - Returns: The assembler to use for the next bytes, and the frames and failures found, in order.
    func feeding(_ bytes: some Sequence<UInt8>) -> (assembler: FrameAssembler, outputs: [Output]) {
        var remaining = ArraySlice(buffer + bytes)
        var outputs: [Output] = []
        while true {
            switch Self.step(remaining) {
            case .wait(let kept):
                return (FrameAssembler(buffer: Array(kept)), outputs)
            case .advance(let rest, let output):
                remaining = rest
                if let output {
                    outputs.append(output)
                }
            }
        }
    }

    /// Examines the buffered bytes once, following the steps of section 3.2.
    private static func step(_ bytes: ArraySlice<UInt8>) -> Step {
        guard let start = headerIndex(in: bytes) else {
            // Keep a final header byte: the second one can arrive in the next notification.
            return .wait(bytes.last == Frame.header[0] ? bytes.suffix(1) : [])
        }
        let candidate = bytes[start...]
        let afterHeader = candidate.dropFirst(Frame.header.count)
        guard let type = afterHeader.first else {
            return .wait(candidate)
        }
        let length: Int
        if let fixed = MessageType.fixedPayloadLengths[type] {
            length = fixed
        } else {
            guard MessageType.received.contains(type) else {
                return .advance(afterHeader, nil)
            }
            guard let lengthByte = afterHeader.dropFirst().first else {
                return .wait(candidate)
            }
            guard lengthByte > 0 else {
                return .advance(afterHeader, .failure(.invalidLength))
            }
            length = Int(lengthByte)
        }
        let total = Frame.overhead + length
        guard candidate.count >= total else {
            return .wait(candidate)
        }
        let body = candidate.dropFirst(Frame.prefixLength)
        let payload = Array(body.prefix(length))
        let checksum = Array(body.dropFirst(length).prefix(Checksum.byteCount))
        guard Checksum(of: payload).bytes == checksum else {
            return .advance(afterHeader, .failure(.checksumMismatch))
        }
        return .advance(candidate.dropFirst(total), .frame(Frame(type: type, payload: payload)))
    }

    /// The index of the first frame header in `bytes`, if it contains one.
    private static func headerIndex(in bytes: ArraySlice<UInt8>) -> Int? {
        bytes.indices.dropLast().first { index in
            bytes[index] == Frame.header[0] && bytes[index + 1] == Frame.header[1]
        }
    }
}
