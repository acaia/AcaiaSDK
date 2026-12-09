#if canImport(os)
import os
#endif

/// Writes the SDK's log messages to the system log, where the platform has one.
struct SDKLog: Sendable {
    /// The subsystem every SDK log message carries.
    static let subsystem = "co.acaia.sdk"

    #if canImport(os)
    /// The system logger.
    private let logger: Logger
    #endif

    /// Creates a log for one part of the SDK.
    ///
    /// - Parameter category: The category shown with each message.
    init(category: String) {
        #if canImport(os)
        logger = Logger(subsystem: Self.subsystem, category: category)
        #endif
    }

    /// Records a normal operation.
    func info(_ message: String) {
        #if canImport(os)
        logger.info("\(message, privacy: .public)")
        #endif
    }

    /// Records a failure.
    func error(_ message: String) {
        #if canImport(os)
        logger.error("\(message, privacy: .public)")
        #endif
    }
}

/// The logs of the SDK.
enum Log {
    /// Scanning and connecting.
    static let central = SDKLog(category: "central")

    /// One connection to a scale.
    static let session = SDKLog(category: "session")

    /// The Bluetooth transport.
    static let bluetooth = SDKLog(category: "bluetooth")
}
