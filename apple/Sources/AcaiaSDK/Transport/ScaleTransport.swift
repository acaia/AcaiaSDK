import Foundation

/// A device a transport found while scanning.
struct TransportDiscovery: Equatable, Sendable {
    /// The identifier to pass to `ScaleTransport.connect(to:)`.
    let id: UUID

    /// The advertised name.
    let name: String

    /// The signal strength in dBm, or `nil` when it is not known.
    let rssi: Int?
}

/// Finds scales and opens links to them.
///
/// The SDK has two transports: Bluetooth, and a simulated one that needs no hardware.
protocol ScaleTransport: Sendable {
    /// Scans for devices.
    ///
    /// - Returns: A stream of discoveries. The scan runs until the consumer stops reading. The
    ///   stream ends with an error when scanning is not possible.
    func scan() -> AsyncThrowingStream<TransportDiscovery, any Error>

    /// Opens a link to a device that a scan reported.
    ///
    /// - Parameter id: The identifier from the discovery.
    /// - Returns: A link that is ready to carry frames in both directions.
    /// - Throws: `AcaiaError` when the link cannot be opened.
    func connect(to id: UUID) async throws -> any ScaleLink
}

/// An open, two-way byte channel to one scale.
protocol ScaleLink: Sendable {
    /// The bytes the scale sends, one element per notification. The stream ends when the link
    /// closes, whichever side closes it.
    var incoming: AsyncStream<[UInt8]> { get }

    /// Writes one command frame to the scale.
    ///
    /// - Throws: `AcaiaError.notConnected` when the link is closed.
    func write(_ bytes: [UInt8]) async throws

    /// Closes the link. Closing a closed link does nothing.
    func close() async
}
