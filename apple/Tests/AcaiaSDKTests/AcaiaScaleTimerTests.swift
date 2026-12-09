import Foundation
import Testing

@testable import AcaiaSDK

/// A link that records each write with the time it arrived.
final class TimedLink: ScaleLink, @unchecked Sendable {
    let incoming: AsyncStream<[UInt8]>
    private let continuation: AsyncStream<[UInt8]>.Continuation
    private let clock = SystemClock()

    /// Guards the mutable state below.
    private let lock = NSLock()

    /// The writes received so far, with the time each one arrived.
    private var recorded: [(bytes: [UInt8], time: Milliseconds)] = []

    init() {
        (incoming, continuation) = AsyncStream.makeStream(of: [UInt8].self)
    }

    /// The writes received so far, in order.
    var writes: [(bytes: [UInt8], time: Milliseconds)] {
        lock.withLock { recorded }
    }

    /// Delivers bytes as one notification from the scale.
    func push(_ bytes: [UInt8]) {
        continuation.yield(bytes)
    }

    func write(_ bytes: [UInt8]) async throws {
        let now = clock.now
        lock.withLock { recorded.append((bytes, now)) }
    }

    func close() async {
        continuation.finish()
    }
}

/// A clock that moves only when a test sets it.
final class ManualClock: SessionClock, @unchecked Sendable {
    /// The number of nanoseconds between two looks at the clock while waiting.
    private static let pollInterval: UInt64 = 1_000_000

    /// Guards the mutable state below.
    private let lock = NSLock()

    /// The time the clock shows.
    private var time: Milliseconds = 0

    var now: Milliseconds {
        lock.withLock { time }
    }

    /// Moves the clock to `time`.
    func set(_ time: Milliseconds) {
        lock.withLock { self.time = time }
    }

    /// Waits, in real time, until a test has moved the clock to `deadline`.
    func sleep(until deadline: Milliseconds) async throws {
        while now < deadline {
            try await Task.sleep(nanoseconds: Self.pollInterval)
        }
    }
}

/// The timer commands: the spacing the protocol asks for, and scales without a timer.
struct AcaiaScaleTimerTests {
    /// Short time constants, with a liveness timeout that the tests cannot reach.
    private static let fast = SessionTiming(heartbeatInterval: 100, notificationRequestDelay: 20, livenessTimeout: 30_000)

    private let link = TimedLink()

    /// Time constants for a clock that stands still: the notification request needs no wait.
    private static let still = SessionTiming(heartbeatInterval: 100, notificationRequestDelay: 0, livenessTimeout: 30_000)

    /// Connects a scale of the given model on the timed link.
    private func connectedScale(
        _ name: String,
        _ model: ScaleModel,
        timing: SessionTiming = fast,
        clock: any SessionClock = SystemClock()
    ) async throws -> AcaiaScale {
        let discovered = DiscoveredScale(id: UUID(), name: name, rssi: nil, model: model)
        let scale = AcaiaScale(scale: discovered, link: link, timing: timing, clock: clock)
        link.push(SampleFrames.event)
        try await scale.start()
        return scale
    }

    /// The times at which the timer commands were written.
    private func timerWriteTimes() -> [Milliseconds] {
        link.writes.filter { $0.bytes[2] == MessageType.timer.rawValue }.map(\.time)
    }

    @Test("Timer commands are written at least 250 ms apart")
    func timerCommandsAreSpaced() async throws {
        let scale = try await connectedScale("ACAIAM-O TEST", .onyx)
        try await scale.stopTimer()
        try await scale.resetTimer()
        try await scale.startTimer()
        try await scale.tare()
        #expect(await eventually { timerWriteTimes().count == 3 })
        let times = timerWriteTimes()
        for (earlier, later) in zip(times, times.dropFirst()) {
            #expect(later - earlier >= AcaiaScale.timerCommandSpacing)
        }
        // Tare does not wait for the timer commands' spacing: it follows them in order.
        #expect(await eventually { link.writes.contains { $0.bytes == Command.tare.frame.bytes } })
        await scale.disconnect()
    }

    @Test("The spacing allows for a clock that counts whole milliseconds")
    func spacingAllowsForWholeMilliseconds() async throws {
        let clock = ManualClock()
        let scale = try await connectedScale("ACAIAM-O TEST", .onyx, timing: Self.still, clock: clock)
        try await scale.stopTimer()
        try await scale.resetTimer()
        #expect(await eventually { timerWriteTimes().count == 1 })
        // Two times that the clock gives 250 ms apart can be almost a millisecond closer.
        clock.set(AcaiaScale.timerCommandSpacing)
        try await Task.sleep(nanoseconds: 50_000_000)
        #expect(timerWriteTimes().count == 1)
        clock.set(AcaiaScale.timerCommandSpacing + 1)
        #expect(await eventually { timerWriteTimes().count == 2 })
        await scale.disconnect()
    }

    @Test("A scale without a timer receives no timer command")
    func noTimerCommandsForUmbra() async throws {
        let scale = try await connectedScale("UMBRA TEST", .umbra)
        #expect(!scale.hasTimer)
        try await scale.startTimer()
        try await scale.stopTimer()
        try await scale.resetTimer()
        try await scale.tare()
        #expect(await eventually { link.writes.contains { $0.bytes == Command.tare.frame.bytes } })
        #expect(timerWriteTimes().isEmpty)
        await scale.disconnect()
    }

    @Test("Only Umbra and a scale treated as Umbra have no timer")
    func onlyUmbraAndScalesTreatedAsUmbraHaveNoTimer() {
        for model in ScaleModel.allCases {
            #expect(model.hasTimer == (model != .umbra && model != .other))
        }
        #expect(!DiscoveredScale(id: UUID(), name: "UMBRA", rssi: nil, model: .umbra).hasTimer)
        // The name ACAIAS does not give the model, so the scale is treated as Umbra. ACAIAS-P is Pyxis2.
        #expect(ScaleModel(advertisedName: "ACAIAS-1A2B")?.hasTimer == false)
        #expect(ScaleModel(advertisedName: "ACAIAS-P1A2B")?.hasTimer == true)
        #expect(DiscoveredScale(id: UUID(), name: "PEARLS", rssi: nil, model: .pearlS).hasTimer)
    }
}
