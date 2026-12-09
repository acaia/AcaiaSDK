import Foundation

/// The load the simulated scale carries over time: a repeating pour.
///
/// The platform is empty, then the load rises at a constant rate, then it holds. At the end of
/// the cycle the load returns to zero, as if the cup were removed.
enum SimulatedPour {
    /// The length of one cycle.
    static let cycle: Milliseconds = 20_000

    /// The time in the cycle at which the load starts to rise.
    static let pourStart: Milliseconds = 2_000

    /// The time in the cycle at which the load stops rising.
    static let pourEnd: Milliseconds = 12_000

    /// The load at the end of the pour, in tenths of a gram.
    static let fullLoad = 1_800

    /// The load at a point in time.
    ///
    /// - Parameter elapsed: The time since the simulation started.
    /// - Returns: The load in tenths of a gram.
    static func load(at elapsed: Milliseconds) -> Int {
        let position = max(elapsed, 0) % cycle
        guard position > pourStart else {
            return 0
        }
        guard position < pourEnd else {
            return fullLoad
        }
        return fullLoad * (position - pourStart) / (pourEnd - pourStart)
    }
}

/// A transport that offers one simulated Onyx and needs no hardware.
struct SimulatedTransport: ScaleTransport {
    /// The name the simulated scale advertises.
    static let scaleName = "ACAIAM-O SIMULATED"

    /// The signal strength the simulated scale reports, in dBm.
    private static let rssi = -50

    /// The one device a scan reports.
    private let discovery = TransportDiscovery(id: UUID(), name: SimulatedTransport.scaleName, rssi: SimulatedTransport.rssi)

    /// The clock the simulated scale runs on.
    private let clock: any SessionClock

    /// Creates the transport.
    ///
    /// - Parameter clock: The clock the simulated scale runs on.
    init(clock: any SessionClock = SystemClock()) {
        self.clock = clock
    }

    /// Reports the simulated scale. See `ScaleTransport.scan()`.
    func scan() -> AsyncThrowingStream<TransportDiscovery, any Error> {
        // Like a real scan, the stream stays open until the consumer stops reading.
        AsyncThrowingStream { continuation in
            continuation.yield(discovery)
        }
    }

    /// Opens a link to the simulated scale. See `ScaleTransport.connect(to:)`.
    func connect(to id: UUID) async throws -> any ScaleLink {
        guard id == discovery.id else {
            throw AcaiaError.scaleNotFound
        }
        let link = SimulatedLink(clock: clock, load: SimulatedPour.load(at:))
        await link.start()
        return link
    }
}

/// A link to a simulated scale that runs in real time.
actor SimulatedLink: ScaleLink {
    /// How often the link asks the simulated scale for notifications.
    private static let stepInterval: Milliseconds = 20

    /// The bytes the simulated scale sends. See `ScaleLink.incoming`.
    nonisolated let incoming: AsyncStream<[UInt8]>

    /// Feeds `incoming`.
    private let continuation: AsyncStream<[UInt8]>.Continuation

    /// The clock the simulated scale runs on.
    private let clock: any SessionClock

    /// The load on the platform as a function of the time since the link opened.
    private let load: @Sendable (Milliseconds) -> Int

    /// The simulated scale.
    private var scale = SimulatedScaleCore()

    /// When the link opened.
    private var openedAt: Milliseconds = 0

    /// The task that produces notifications, or `nil` when the link is not open.
    private var runner: Task<Void, Never>?

    /// Creates a closed link. Call `start()` to open it.
    ///
    /// - Parameters:
    ///   - clock: The clock the simulated scale runs on.
    ///   - load: The load in tenths of a gram, as a function of the time since the link opened.
    init(clock: any SessionClock, load: @escaping @Sendable (Milliseconds) -> Int) {
        self.clock = clock
        self.load = load
        (incoming, continuation) = AsyncStream.makeStream(of: [UInt8].self)
    }

    deinit {
        runner?.cancel()
        continuation.finish()
    }

    /// Opens the link.
    func start() {
        guard runner == nil else {
            return
        }
        openedAt = clock.now
        runner = Task { [weak self, clock] in
            while true {
                do {
                    try await clock.sleep(until: clock.now + Self.stepInterval)
                } catch {
                    return // The link closed.
                }
                guard let self else {
                    return
                }
                await self.step()
            }
        }
    }

    /// Passes one write to the simulated scale. See `ScaleLink.write(_:)`.
    func write(_ bytes: [UInt8]) async throws {
        guard runner != nil else {
            throw AcaiaError.notConnected
        }
        scale.receive(bytes, at: clock.now)
    }

    /// Closes the link. See `ScaleLink.close()`.
    func close() {
        runner?.cancel()
        runner = nil
        continuation.finish()
    }

    /// Moves the simulated scale to the current time and delivers its notifications.
    private func step() {
        let now = clock.now
        scale.setLoad(tenthsOfGram: load(now - openedAt))
        scale.advance(to: now).forEach { continuation.yield($0) }
    }
}
