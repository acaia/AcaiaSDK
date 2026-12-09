import Foundation
import Testing

@testable import AcaiaSDK

/// Polls a condition until it holds or the timeout passes.
///
/// - Returns: Whether the condition held in time.
func eventually(timeout: Milliseconds = 3_000, _ condition: @Sendable () async -> Bool) async -> Bool {
    let clock = SystemClock()
    let deadline = clock.now + timeout
    while clock.now < deadline {
        if await condition() {
            return true
        }
        do {
            try await clock.sleep(until: clock.now + 5)
        } catch {
            return false // The test was cancelled.
        }
    }
    return await condition()
}

/// Returns the first element of a stream that matches, or `nil` when none arrives in time.
func firstValue<Element: Sendable>(
    of stream: AsyncStream<Element>,
    timeout: Milliseconds = 3_000,
    where matches: @escaping @Sendable (Element) -> Bool = { _ in true }
) async -> Element? {
    await withTaskGroup(of: Element?.self) { group in
        group.addTask {
            await stream.first(where: matches)
        }
        group.addTask {
            let clock = SystemClock()
            do {
                try await clock.sleep(until: clock.now + timeout)
            } catch {
                // The other task finished first.
            }
            return nil
        }
        let first = await group.next() ?? nil
        group.cancelAll()
        return first
    }
}

/// A link that a test controls: it records writes and delivers the bytes the test pushes.
final class FakeLink: ScaleLink, @unchecked Sendable {
    let incoming: AsyncStream<[UInt8]>

    /// Feeds `incoming`.
    private let continuation: AsyncStream<[UInt8]>.Continuation

    /// Guards the mutable state below.
    private let lock = NSLock()

    /// The writes received so far.
    private var recordedWrites: [[UInt8]] = []

    /// Whether `close()` has been called.
    private var closed = false

    /// When `true`, every write fails.
    private var failing = false

    /// Creates an open link.
    init() {
        (incoming, continuation) = AsyncStream.makeStream(of: [UInt8].self)
    }

    /// The writes received so far, in order.
    var writes: [[UInt8]] {
        lock.withLock { recordedWrites }
    }

    /// Whether the SDK closed the link.
    var isClosed: Bool {
        lock.withLock { closed }
    }

    /// Makes every later write fail.
    func failWrites() {
        lock.withLock { failing = true }
    }

    /// Delivers bytes as one notification from the scale.
    func push(_ bytes: [UInt8]) {
        continuation.yield(bytes)
    }

    /// Ends the link from the scale's side.
    func drop() {
        continuation.finish()
    }

    func write(_ bytes: [UInt8]) async throws {
        try lock.withLock {
            guard !failing else {
                throw AcaiaError.notConnected
            }
            recordedWrites.append(bytes)
        }
    }

    func close() async {
        lock.withLock { closed = true }
        continuation.finish()
    }
}

/// Records whether a scan of a `FakeTransport` has ended.
final class ScanProbe: @unchecked Sendable {
    /// Guards the mutable state below.
    private let lock = NSLock()

    /// The number of scans that have ended.
    private var ended = 0

    /// The number of scans that have ended, for any reason.
    var endedScanCount: Int {
        lock.withLock { ended }
    }

    /// Records the end of one scan.
    func scanEnded() {
        lock.withLock { ended += 1 }
    }
}

/// A transport that a test controls: it reports fixed discoveries and hands out one link.
struct FakeTransport: ScaleTransport {
    /// The devices a scan reports.
    let discoveries: [TransportDiscovery]

    /// The link every connection returns.
    let link: FakeLink

    /// The error a scan ends with, if any.
    var scanError: AcaiaError?

    /// When `true`, a scan stays open after its discoveries, like a real scan.
    var staysOpen = false

    /// Records the scans that have ended.
    let probe = ScanProbe()

    func scan() -> AsyncThrowingStream<TransportDiscovery, any Error> {
        AsyncThrowingStream { continuation in
            continuation.onTermination = { [probe] _ in
                probe.scanEnded()
            }
            discoveries.forEach { continuation.yield($0) }
            if !staysOpen {
                continuation.finish(throwing: scanError)
            }
        }
    }

    func connect(to id: UUID) async throws -> any ScaleLink {
        guard discoveries.contains(where: { $0.id == id }) else {
            throw AcaiaError.scaleNotFound
        }
        return link
    }
}

@Suite("AcaiaScale")
struct AcaiaScaleTests {
    /// Short time constants, with a liveness timeout long enough that a busy test machine does
    /// not trip it.
    private static let fast = SessionTiming(heartbeatInterval: 100, notificationRequestDelay: 20, livenessTimeout: 30_000)

    /// The link under test.
    private let link = FakeLink()

    /// A discovered Onyx.
    private let discovered = DiscoveredScale(id: UUID(), name: "ACAIAM-O TEST", rssi: -40, model: .onyx)

    /// A discovered original Pearl. Its name begins with `PROCHBT`, so it gets the heartbeat.
    private let originalPearl = DiscoveredScale(id: UUID(), name: "PROCHBT001", rssi: -40, model: .pearlOrLunar)

    /// Creates a scale on the fake link that has not started.
    private func makeScale(
        _ scale: DiscoveredScale? = nil,
        timing: SessionTiming = AcaiaScaleTests.fast
    ) -> AcaiaScale {
        AcaiaScale(scale: scale ?? discovered, link: link, timing: timing, clock: SystemClock())
    }

    /// Creates a scale and completes the connection sequence.
    private func connectedScale(_ discovered: DiscoveredScale? = nil) async throws -> AcaiaScale {
        let scale = makeScale(discovered)
        link.push(SampleFrames.event)
        try await scale.start()
        return scale
    }

    /// The bytes of a command frame.
    private func bytes(_ command: Command) -> [UInt8] {
        command.frame.bytes
    }

    /// Starting sends the three commands of the connection sequence in order.
    @Test("Start runs the connection sequence")
    func startRunsConnectionSequence() async throws {
        let scale = try await connectedScale()
        // `start()` returns when the request is queued; the writer task sends it a moment later.
        let sequence = [bytes(.identify), bytes(.notificationRequest)]
        #expect(await eventually { Array(link.writes.prefix(2)) == sequence })
        #expect(await scale.isConnected)
        #expect(await firstValue(of: scale.connectionStates) == .connected)
        #expect(scale.id == discovered.id)
        #expect(scale.name == "ACAIAM-O TEST")
    }

    /// A scale can be started only once.
    @Test("Starting twice fails")
    func startingTwiceFails() async throws {
        let scale = try await connectedScale()
        await #expect(throws: AcaiaError.connectionFailed) {
            try await scale.start()
        }
    }

    /// The streams deliver the decoded weight, timer, and battery level.
    @Test("Streams deliver weight, timer, and battery")
    func streamsDeliverReadings() async throws {
        let scale = try await connectedScale()
        link.push(SampleFrames.status)
        let weight = await firstValue(of: scale.weightUpdates)
        #expect(weight == Weight(value: Decimal(string: "2.6") ?? 0, unit: .grams, decimalPlaces: 1, isStable: true))
        #expect(weight?.doubleValue == 2.6)
        #expect(await firstValue(of: scale.timerUpdates) == ScaleTimer(elapsed: 0, state: .ready))
        #expect(await firstValue(of: scale.batteryUpdates) == 100)
    }

    /// The status stream delivers each status message. Onyx reports no unit.
    @Test("Status stream delivers the status")
    func statusStreamDeliversStatus() async throws {
        let scale = try await connectedScale()
        link.push(SampleFrames.status)
        #expect(await firstValue(of: scale.statusUpdates) == ScaleStatus(batteryPercent: 100, unit: nil))
    }

    /// A model that reports its unit in the status message delivers it.
    @Test("Status carries the unit on models that report it")
    func statusCarriesUnit() async throws {
        let pearlS = DiscoveredScale(id: UUID(), name: "PEARLS-1234", rssi: nil, model: .pearlS)
        let scale = AcaiaScale(scale: pearlS, link: link, timing: Self.fast, clock: SystemClock())
        link.push(SampleFrames.event)
        try await scale.start()
        link.push(Frame(type: MessageType.status.rawValue, payload: [0x03, 0x7F, 0x05]).bytes)
        #expect(await firstValue(of: scale.statusUpdates) == ScaleStatus(batteryPercent: 100, unit: .ounces))
    }

    /// The status request is written to the scale.
    @Test("Status request is written to the scale")
    func statusRequestIsWritten() async throws {
        let scale = try await connectedScale()
        try await scale.requestStatus()
        #expect(await eventually { link.writes.contains(bytes(.statusRequest)) })
    }

    /// The battery level is delivered when it changes, and never above 100 %.
    @Test("Battery is delivered on change and capped at 100")
    func batteryOnChange() async throws {
        let scale = try await connectedScale()
        let levels = scale.batteryUpdates
        let status = { (percent: UInt8) in Frame(type: MessageType.status.rawValue, payload: [0x02, percent]).bytes }
        [status(80), status(80), status(79), status(127), status(100)].forEach(link.push)
        #expect(await firstValue(of: scale.batteryUpdates) { $0 == 100 } == 100)
        await scale.disconnect()
        #expect(await levels.reduce(into: []) { $0.append($1) } == [80, 79, 100])
    }

    /// The command methods write the command frames.
    @Test("Commands are written to the scale")
    func commandsAreWritten() async throws {
        let scale = try await connectedScale()
        try await scale.tare()
        try await scale.startTimer()
        try await scale.stopTimer()
        try await scale.resetTimer()
        // Each timer command carries the next value of the counter. Tare does not.
        let expected = [
            bytes(.tare), bytes(.timer(.start, counter: 0)), bytes(.timer(.stop, counter: 1)),
            bytes(.timer(.reset, counter: 2)),
        ]
        #expect(await eventually { link.writes.filter { expected.contains($0) } == expected })
    }

    /// The event intervals are written as a notification request with the intervals in it.
    @Test("Event intervals are written to the scale")
    func eventIntervalsAreWritten() async throws {
        let scale = try await connectedScale()
        try await scale.setEventIntervals(EventIntervals(weight: 0.1, timer: 0.2, battery: 20))
        let expected: [UInt8] = [0xEF, 0xDD, 0x0C, 0x09, 0x00, 0x01, 0x01, 0x02, 0x02, 0x02, 0x03, 0x04, 0x12, 0x06]
        #expect(await eventually { link.writes.contains(expected) })
    }

    /// The original Pearl gets a heartbeat before identify, and then repeatedly.
    @Test("Heartbeat repeats on the original Pearl")
    func heartbeatRepeats() async throws {
        let scale = try await connectedScale(originalPearl)
        #expect(await eventually { link.writes.first == bytes(.heartbeat) })
        #expect(await eventually { link.writes.filter { $0 == bytes(.heartbeat) }.count >= 3 })
        #expect(await scale.isConnected)
    }

    /// Every other scale gets no heartbeat.
    @Test("No heartbeat to other scales")
    func noHeartbeat() async throws {
        let scale = try await connectedScale()
        try await Task.sleep(for: .milliseconds(5 * Self.fast.heartbeatInterval))
        #expect(!link.writes.contains(bytes(.heartbeat)))
        #expect(await scale.isConnected)
    }

    /// Disconnecting closes the link, ends the streams, and makes commands fail.
    @Test("Disconnect ends the session")
    func disconnectEndsSession() async throws {
        let scale = try await connectedScale()
        let states = scale.connectionStates
        await scale.disconnect()
        await scale.disconnect()
        #expect(link.isClosed)
        #expect(await states.reduce(into: []) { $0.append($1) } == [.connected, .disconnected(.requested)])
        #expect(await scale.isConnected == false)
        await #expect(throws: AcaiaError.notConnected) {
            try await scale.tare()
        }
        await #expect(throws: AcaiaError.notConnected) {
            try await scale.requestStatus()
        }
        #expect(await firstValue(of: scale.connectionStates) == .disconnected(.requested))
    }

    /// A link that drops is reported as a lost connection.
    @Test("A dropped link is reported")
    func droppedLinkIsReported() async throws {
        let scale = try await connectedScale()
        link.drop()
        let state = await firstValue(of: scale.connectionStates) { $0 != .connected }
        #expect(state == .disconnected(.connectionLost))
        #expect(await firstValue(of: scale.weightUpdates) != nil)
    }

    /// A scale that never sends data makes the connection attempt fail.
    @Test("Start fails when the scale stays silent")
    func startFailsOnSilence() async {
        let silent = SessionTiming(heartbeatInterval: 50, notificationRequestDelay: 10, livenessTimeout: 150)
        let scale = makeScale(timing: silent)
        await #expect(throws: AcaiaError.connectionLost) {
            try await scale.start()
        }
        #expect(link.isClosed)
    }

    /// A failed write ends the connection.
    @Test("A failed write ends the connection")
    func failedWriteEndsConnection() async throws {
        let scale = try await connectedScale()
        link.failWrites()
        try await scale.tare()
        let state = await firstValue(of: scale.connectionStates) { $0 != .connected }
        #expect(state == .disconnected(.connectionLost))
    }

    /// Cancelling the task that is connecting ends the attempt.
    @Test("Cancelling start ends the attempt")
    func cancellingStart() async {
        let scale = makeScale()
        let attempt = Task {
            try await scale.start()
        }
        #expect(await eventually { link.writes.count >= 3 })
        attempt.cancel()
        await #expect(throws: CancellationError.self) {
            try await attempt.value
        }
        #expect(await eventually { link.isClosed })
    }

    /// The raw packets show the connection sequence and the notifications, in order.
    @Test("Raw packets include the connection sequence and received data")
    func rawPacketsShowTraffic() async throws {
        let scale = try await connectedScale()
        link.push(SampleFrames.status)
        let request = bytes(.notificationRequest)
        #expect(await firstValue(of: scale.rawPackets) { $0.direction == .sent && $0.bytes == request } != nil)
        #expect(await firstValue(of: scale.rawPackets) { $0.bytes == SampleFrames.status } != nil)
        await scale.disconnect()

        let packets = await scale.rawPackets.reduce(into: []) { $0.append($1) }
        let sent = packets.filter { $0.direction == .sent }.map(\.bytes)
        let received = packets.filter { $0.direction == .received }.map(\.bytes)
        #expect(Array(sent.prefix(2)) == [bytes(.identify), request])
        #expect(received == [SampleFrames.event, SampleFrames.status])
        #expect(packets.first { $0.direction == .sent }?.hexString == "EF DD 0B 30 31 32 33 34 35 36 37 38 39 30 31 32 33 34 9A 6D")
        #expect(packets.map(\.timestamp) == packets.map(\.timestamp).sorted())
    }

    /// A scale that is no longer referenced closes its link.
    @Test("Releasing the scale closes the link")
    func releasingScaleClosesLink() async throws {
        var scale: AcaiaScale? = try await connectedScale()
        let weights = try #require(scale?.weightUpdates)
        scale = nil
        #expect(await eventually { link.isClosed })
        #expect(await weights.reduce(into: []) { $0.append($1) }.count == 1)
    }

    /// Disconnecting while the link is already going down still waits until the link is closed.
    @Test("Disconnect waits for a link that is already closing")
    func disconnectWaitsForClose() async throws {
        let scale = try await connectedScale()
        link.drop()
        await scale.disconnect()
        #expect(await eventually { link.isClosed })
        #expect(await scale.isConnected == false)
    }

    /// A rejected frame does not disturb the session.
    @Test("A corrupted frame is skipped")
    func corruptedFrameIsSkipped() async throws {
        let scale = try await connectedScale()
        link.push(Array(SampleFrames.status.dropLast()) + [0xFF])
        link.push(SampleFrames.status)
        #expect(await firstValue(of: scale.batteryUpdates) == 100)
    }
}

@Suite("AcaiaCentral")
struct AcaiaCentralTests {
    /// Reads every scale a scan reports until the scan ends.
    private func scales(from central: AcaiaCentral) async throws -> [DiscoveredScale] {
        try await central.scan().reduce(into: []) { $0.append($1) }
    }

    /// A scan reports supported scales and leaves out other devices.
    @Test("Scan reports only supported scales")
    func scanFiltersByName() async throws {
        let onyx = TransportDiscovery(id: UUID(), name: "acaiam-o1234", rssi: -60)
        let other = TransportDiscovery(id: UUID(), name: "Headphones", rssi: -30)
        let central = AcaiaCentral(transport: FakeTransport(discoveries: [other, onyx], link: FakeLink()))
        let found = try await scales(from: central)
        #expect(found.map(\.id) == [onyx.id])
        #expect(found.first?.name == "acaiam-o1234")
        #expect(found.first?.rssi == -60)
    }

    /// A scan reports every model of section 7 of the protocol.
    @Test("Scan reports every supported model")
    func scanReportsEveryModel() async throws {
        let expected: [(name: String, model: ScaleModel)] = [
            ("ACAIAM-O1234", .onyx), ("PEARLS-1234", .pearlS), ("PEARL-1234", .pearl), ("LUNAR-1234", .lunar),
            ("PYXIS-1234", .pyxis), ("CINCO-1234", .cinco), ("ACAIAS-P1234", .pyxis2), ("UMBRA-1234", .umbra),
            ("COSMO-1234", .cosmo), ("PROCHBT001", .pearlOrLunar), ("ACAIAS-1234", .other),
        ]
        let discoveries = expected.map { TransportDiscovery(id: UUID(), name: $0.name, rssi: nil) }
        let central = AcaiaCentral(transport: FakeTransport(discoveries: discoveries, link: FakeLink()))
        let found = try await scales(from: central)
        #expect(found.map(\.name) == expected.map(\.name))
        #expect(found.map(\.model) == expected.map(\.model))
    }

    /// A scan that cannot run ends with the transport's error.
    @Test("Scan passes on the transport's error")
    func scanPassesOnError() async {
        let transport = FakeTransport(discoveries: [], link: FakeLink(), scanError: .bluetoothUnavailable(.poweredOff))
        let central = AcaiaCentral(transport: transport)
        await #expect(throws: AcaiaError.bluetoothUnavailable(.poweredOff)) {
            _ = try await scales(from: central)
        }
    }

    /// A scan that the application stops reading, or never reads, ends the transport's scan.
    @Test("A scan ends when its stream is abandoned")
    func abandonedScanEnds() async throws {
        let onyx = TransportDiscovery(id: UUID(), name: "ACAIAM-O1234", rssi: nil)
        let transport = FakeTransport(discoveries: [onyx], link: FakeLink(), staysOpen: true)
        let central = AcaiaCentral(transport: transport)

        // Read one scale, then stop reading.
        #expect(try await central.scan().first { _ in true }?.id == onyx.id)
        #expect(await eventually { transport.probe.endedScanCount == 1 })

        // Start a scan and release the stream without reading it.
        _ = central.scan()
        #expect(await eventually { transport.probe.endedScanCount == 2 })

        // Cancel the task that is reading.
        let reader = Task {
            for try await _ in central.scan() {}
        }
        reader.cancel()
        try await reader.value
        #expect(await eventually { transport.probe.endedScanCount == 3 })
    }

    /// A value built for previews carries the model of its name, and other names are refused.
    @Test("A discovered scale can be built from a supported name")
    func discoveredScaleFromName() {
        let id = UUID()
        let scale = DiscoveredScale(id: id, name: "ACAIAM-O PREVIEW", rssi: -55)
        #expect(scale?.id == id)
        #expect(scale?.rssi == -55)
        #expect(scale?.model == .onyx)
        #expect(DiscoveredScale(id: id, name: "Headphones") == nil)
    }

    /// Connecting with intervals sends them in the notification request of the connection
    /// sequence, and the standard request is not sent.
    @Test("Connecting with intervals asks for them")
    func connectWithIntervals() async throws {
        let link = FakeLink()
        link.push(SampleFrames.event)
        let onyx = TransportDiscovery(id: UUID(), name: "ACAIAM-O1234", rssi: nil)
        let timing = SessionTiming(heartbeatInterval: 100, notificationRequestDelay: 20, livenessTimeout: 30_000)
        let central = AcaiaCentral(transport: FakeTransport(discoveries: [onyx], link: link), timing: timing)
        let found = try #require(try await scales(from: central).first)
        let intervals = EventIntervals(weight: 0.1, timer: 0.2, battery: 20)
        let scale = try await central.connect(to: found, intervals: intervals)
        let expected: [UInt8] = [0xEF, 0xDD, 0x0C, 0x09, 0x00, 0x01, 0x01, 0x02, 0x02, 0x02, 0x03, 0x04, 0x12, 0x06]
        #expect(await eventually { link.writes.contains(expected) })
        #expect(!link.writes.contains(Command.notificationRequest.frame.bytes))
        await scale.disconnect()
    }

    /// Connecting to a scale the transport does not know fails.
    @Test("Connecting to an unknown scale fails")
    func connectUnknownScale() async {
        let central = AcaiaCentral(transport: FakeTransport(discoveries: [], link: FakeLink()))
        let unknown = DiscoveredScale(id: UUID(), name: "ACAIAM-O", rssi: nil, model: .onyx)
        await #expect(throws: AcaiaError.scaleNotFound) {
            _ = try await central.connect(to: unknown)
        }
    }

    /// The simulated central works end to end: scan, connect, read, command, disconnect.
    @Test("Simulated scale works end to end")
    func simulatedScaleEndToEnd() async throws {
        let central = AcaiaCentral.simulated()
        let discovered = try #require(try await central.scan().first { _ in true })
        #expect(discovered.name == SimulatedTransport.scaleName)

        let scale = try await central.connect(to: discovered)
        #expect(await firstValue(of: scale.weightUpdates)?.unit == .grams)
        #expect(await firstValue(of: scale.batteryUpdates) == 87)
        #expect(await firstValue(of: scale.timerUpdates)?.state == .ready)

        try await scale.startTimer()
        let running = await firstValue(of: scale.timerUpdates) { $0.state == .running && $0.elapsed > 0 }
        #expect(running != nil)

        await scale.disconnect()
        #expect(await firstValue(of: scale.connectionStates) == .disconnected(.requested))
    }

    /// Every error has a description for the user.
    @Test("Errors have descriptions", arguments: [
        AcaiaError.bluetoothUnavailable(.poweredOff), .bluetoothUnavailable(.unauthorized),
        .bluetoothUnavailable(.unsupported), .scaleNotFound, .connectionFailed, .connectionTimedOut,
        .serviceNotFound, .connectionLost, .notConnected,
    ])
    func errorsHaveDescriptions(_ error: AcaiaError) {
        #expect(error.errorDescription?.isEmpty == false)
    }
}
