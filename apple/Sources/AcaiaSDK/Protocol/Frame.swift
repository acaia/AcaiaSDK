/// The message types of the Acaia Open Protocol.
enum MessageType: UInt8, Sendable {
    /// Heartbeat command, application to scale.
    case heartbeat = 0x00

    /// Tare command, application to scale.
    case tare = 0x04

    /// Status request command, application to scale.
    case statusRequest = 0x06

    /// Status message, scale to application.
    case status = 0x08

    /// Identify command, application to scale.
    case identify = 0x0B

    /// Notification request (application to scale) and event message (scale to application).
    case event = 0x0C

    /// Timer command (application to scale) and timer message (scale to application).
    case timer = 0x0D

    /// The message types an application receives whose payload begins with a length byte.
    static let received: Set<UInt8> = [status.rawValue, event.rawValue]

    /// The message types an application receives whose payload has a fixed length, with that
    /// length in bytes.
    static let fixedPayloadLengths: [UInt8: Int] = [timer.rawValue: 2]
}

/// One protocol frame: header, message type, payload, and checksum.
///
/// See section 3 of the Acaia Open Protocol.
struct Frame: Equatable, Sendable {
    /// The two bytes that begin every frame.
    static let header: [UInt8] = [0xEF, 0xDD]

    /// The number of bytes before the payload: the header and the message type.
    static let prefixLength = header.count + 1

    /// The number of bytes in a frame besides the payload: header, message type, and checksum.
    static let overhead = prefixLength + Checksum.byteCount

    /// The message type byte.
    let type: UInt8

    /// The payload bytes, without header, message type, or checksum.
    let payload: [UInt8]

    /// The complete frame as it is written to, or read from, the scale.
    var bytes: [UInt8] {
        Self.header + [type] + payload + Checksum(of: payload).bytes
    }
}
