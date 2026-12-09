/// The checksum of a frame payload, as defined in section 3 of the Acaia Open Protocol.
///
/// The checksum covers the payload only, not the frame header or the message type.
struct Checksum: Equatable, Sendable {
    /// The number of checksum bytes at the end of a frame.
    static let byteCount = 2

    /// The sum of the payload bytes at even indices, modulo 256.
    let first: UInt8

    /// The sum of the payload bytes at odd indices, modulo 256.
    let second: UInt8

    /// The two checksum bytes in the order they appear in a frame.
    var bytes: [UInt8] { [first, second] }

    /// Computes the checksum of a payload.
    ///
    /// - Parameter payload: The payload bytes of a frame. An empty payload has the checksum `00 00`.
    init(of payload: some Sequence<UInt8>) {
        var even: UInt8 = 0
        var odd: UInt8 = 0
        for (index, byte) in payload.enumerated() {
            if index.isMultiple(of: 2) {
                even &+= byte
            } else {
                odd &+= byte
            }
        }
        first = even
        second = odd
    }
}
