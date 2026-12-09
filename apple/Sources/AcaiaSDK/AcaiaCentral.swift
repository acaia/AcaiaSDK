import Foundation

/// Finds Acaia scales and connects to them.
///
/// ```swift
/// let central = AcaiaCentral()
/// for try await discovered in central.scan() {
///     let scale = try await central.connect(to: discovered)
///     break
/// }
/// ```
///
/// Create one instance and keep it for as long as the application uses scales.
///
/// On iOS, add `NSBluetoothAlwaysUsageDescription` to the application's `Info.plist`. The system
/// asks the user for permission at the first scan.
public final class AcaiaCentral: Sendable {
    /// Finds devices and opens links.
    private let transport: any ScaleTransport

    /// The time constants of the sessions this central creates.
    private let timing: SessionTiming

    /// The clock of the sessions this central creates.
    private let clock: any SessionClock

    /// Creates a central on a given transport.
    init(transport: any ScaleTransport, timing: SessionTiming = .standard, clock: any SessionClock = SystemClock()) {
        self.transport = transport
        self.timing = timing
        self.clock = clock
    }

    #if canImport(CoreBluetooth)
    /// Creates a central that uses Bluetooth.
    public convenience init() {
        self.init(transport: CoreBluetoothTransport { ScaleModel(advertisedName: $0) != nil })
    }
    #endif

    /// Creates a central that offers one simulated Onyx and needs no hardware.
    ///
    /// Use it in the iOS Simulator, in previews, and in tests. The simulated scale carries a load
    /// that rises and holds in a repeating cycle, and it answers the tare and timer commands.
    public static func simulated() -> AcaiaCentral {
        AcaiaCentral(transport: SimulatedTransport())
    }

    /// Scans for supported scales.
    ///
    /// The scan starts at once. It runs until the task that reads the stream stops reading or is
    /// cancelled, or until the stream is released. A scale can be reported more than once.
    ///
    /// - Returns: A stream of the scales found. It ends with ``AcaiaError/bluetoothUnavailable(_:)``
    ///   when Bluetooth cannot be used.
    public func scan() -> AsyncThrowingStream<DiscoveredScale, any Error> {
        let discoveries = transport.scan()
        Log.central.info("scan started")
        return AsyncThrowingStream { continuation in
            let task = Task {
                do {
                    for try await discovery in discoveries {
                        guard let model = ScaleModel(advertisedName: discovery.name) else {
                            continue
                        }
                        continuation.yield(
                            DiscoveredScale(id: discovery.id, name: discovery.name, rssi: discovery.rssi, model: model)
                        )
                    }
                    continuation.finish()
                } catch {
                    Log.central.error("scan failed: \(error)")
                    continuation.finish(throwing: error)
                }
            }
            continuation.onTermination = { _ in
                task.cancel()
            }
        }
    }

    /// Connects to a scale and waits until it sends data.
    ///
    /// - Parameters:
    ///   - scale: A scale that ``scan()`` reported.
    ///   - intervals: How often the scale reports the weight, the timer, and the battery level.
    ///     ``AcaiaScale/setEventIntervals(_:)`` changes them later.
    /// - Returns: The connected scale.
    /// - Throws: ``AcaiaError`` when the connection cannot be established, or `CancellationError`
    ///   when the task is cancelled.
    public func connect(to scale: DiscoveredScale, intervals: EventIntervals = .standard) async throws -> AcaiaScale {
        Log.central.info("connecting to \(scale.name)")
        do {
            let link = try await transport.connect(to: scale.id)
            let connected = AcaiaScale(
                scale: scale,
                link: link,
                timing: timing,
                clock: clock,
                intervals: intervals
            )
            try await connected.start()
            return connected
        } catch {
            Log.central.error("connecting to \(scale.name) failed: \(error)")
            throw error
        }
    }
}
