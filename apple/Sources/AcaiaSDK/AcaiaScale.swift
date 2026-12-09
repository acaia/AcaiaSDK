import Foundation

/// A connected Acaia scale.
///
/// Get one from ``AcaiaCentral/connect(to:)``. Read the weight, the timer, the battery level, and
/// the status from the update streams, and send the tare and timer commands with the methods.
///
/// ```swift
/// let scale = try await central.connect(to: discovered)
/// for await weight in scale.weightUpdates {
///     print(weight.value, weight.isStable)
/// }
/// ```
///
/// Every stream first yields the latest value, then each later one, and ends when the connection
/// ends. A stream opened after the connection ended yields the last value and then ends.
///
/// Keep a reference to the scale for as long as you use it. The streams do not keep it alive:
/// when the last reference goes away, the connection closes and the streams end.
///
/// A scale does not reconnect: after ``ConnectionState/disconnected(_:)``, connect again.
public actor AcaiaScale {
    /// The stage of the connection.
    private enum Phase: Sendable {
        /// Created, and `start()` has not been called.
        case idle

        /// The connection sequence is running.
        case connecting

        /// The scale is sending data.
        case connected

        /// The connection ended.
        case disconnected
    }

    /// The identifier of the scale, equal to ``DiscoveredScale/id``.
    public nonisolated let id: UUID

    /// The Bluetooth name of the scale.
    public nonisolated let name: String

    /// Whether the scale has a timer, equal to ``DiscoveredScale/hasTimer``. On a scale without
    /// one, the timer functions do nothing.
    public nonisolated let hasTimer: Bool

    /// The channel to the scale.
    private let link: any ScaleLink

    /// The source of time for the connection sequence, heartbeats, and the liveness check.
    private let clock: any SessionClock

    /// Accepts commands for the writer task, which sends them in order.
    private let outbox: AsyncStream<Command>.Continuation

    /// The commands waiting to be written.
    private let outgoing: AsyncStream<Command>

    /// Delivers weight readings.
    private let weights = Broadcaster<Weight>()

    /// Delivers timer readings.
    private let timers = Broadcaster<ScaleTimer>()

    /// Delivers battery levels.
    private let batteries = Broadcaster<Int>()

    /// Delivers status messages.
    private let statuses = Broadcaster<ScaleStatus>()

    /// Delivers connection states.
    private let states = Broadcaster<ConnectionState>()

    /// Delivers the raw packets, and replays the recent ones so that a new subscriber also sees
    /// the connection sequence.
    private let packets = Broadcaster<RawPacket>(replay: Broadcaster<RawPacket>.bufferSize)

    /// The protocol logic of the connection.
    private var core: SessionCore

    /// The stage of the connection.
    private var phase = Phase.idle

    /// The tasks that read and write.
    private var tasks: [Task<Void, Never>] = []

    /// The task that waits for the next deadline of the session.
    private var timekeeper: Task<Void, Never>?

    /// Resumed when the connection sequence completes or fails.
    private var readyContinuation: CheckedContinuation<Void, any Error>?

    /// Closes the link. Set when the connection ends, so that every caller can wait for it.
    private var closeTask: Task<Void, Never>?

    /// The battery level delivered most recently.
    private var lastBattery: Int?

    /// When the writer last finished writing a timer command, or `nil` before the first one.
    private var lastTimerCommand: Milliseconds?

    /// The shortest time between two timer commands. A scale can miss a timer command that
    /// directly follows another one. See section 5.5 of the Acaia Open Protocol.
    static let timerCommandSpacing: Milliseconds = 250

    /// The step of the session's clock. The clock drops the fraction of each time, so two times
    /// that it gives 250 ms apart can be almost one step closer. The wait between two timer
    /// commands is one step longer for that reason.
    private static let clockStep: Milliseconds = 1

    /// Creates a scale for an open link. Call `start()` before use.
    ///
    /// - Parameters:
    ///   - intervals: How often the scale is asked to report.
    init(
        scale: DiscoveredScale,
        link: any ScaleLink,
        timing: SessionTiming,
        clock: any SessionClock,
        intervals: EventIntervals = .standard
    ) {
        id = scale.id
        name = scale.name
        hasTimer = scale.hasTimer
        self.link = link
        self.clock = clock
        core = SessionCore(
            model: scale.model,
            sendsHeartbeat: scale.needsHeartbeat,
            timing: timing,
            intervals: intervals
        )
        (outgoing, outbox) = AsyncStream.makeStream(of: Command.self)
    }

    deinit {
        tasks.forEach { $0.cancel() }
        timekeeper?.cancel()
        outbox.finish()
        if closeTask == nil {
            Task { [link] in await link.close() }
        }
        // Last, because the deinitializer cannot read actor state after a call on `self`.
        finishStreams()
    }

    // MARK: - Reading

    /// Whether the scale is connected.
    public var isConnected: Bool {
        phase == .connected
    }

    /// The weight, each time the scale reports it. Onyx reports about ten times per second.
    public nonisolated var weightUpdates: AsyncStream<Weight> {
        weights.stream()
    }

    /// The timer, each time the scale reports it. See ``ScaleTimer/state`` for the models that
    /// report the timer state.
    public nonisolated var timerUpdates: AsyncStream<ScaleTimer> {
        timers.stream()
    }

    /// The battery level in percent, 0 to 100, each time it changes.
    public nonisolated var batteryUpdates: AsyncStream<Int> {
        batteries.stream()
    }

    /// The status, each time the scale reports it.
    ///
    /// Onyx reports it about once per second. To get the status from a scale that reports it
    /// less often, call ``requestStatus()``.
    public nonisolated var statusUpdates: AsyncStream<ScaleStatus> {
        statuses.stream()
    }

    /// The connection state, each time it changes.
    public nonisolated var connectionStates: AsyncStream<ConnectionState> {
        states.stream()
    }

    /// The raw bytes of every write to the scale and every notification from it, for diagnostics
    /// and for learning the protocol. The stream starts with the most recent packets, which
    /// right after connecting include the connection sequence.
    ///
    /// The SDK has no way to send bytes of your own: packets are for reading only.
    public nonisolated var rawPackets: AsyncStream<RawPacket> {
        packets.stream()
    }

    // MARK: - Commands

    /// Sets the current weight as zero.
    ///
    /// The scale does not confirm the command. The weight updates show the result.
    ///
    /// - Throws: ``AcaiaError/notConnected`` when the scale is not connected.
    public func tare() throws(AcaiaError) {
        try send(.tare)
    }

    /// Starts the timer.
    ///
    /// On Onyx and Pyxis2, the timer starts only from the ready state. To restart a stopped
    /// timer, call ``resetTimer()`` first, and then this function.
    ///
    /// The scale can miss a timer command that directly follows another one, so the SDK writes
    /// each timer command at least 250 ms after the previous one. On a scale without a timer,
    /// such as Umbra (see ``hasTimer``), the timer functions do nothing.
    ///
    /// - Throws: ``AcaiaError/notConnected`` when the scale is not connected.
    public func startTimer() throws(AcaiaError) {
        try sendTimer(.start)
    }

    /// Stops the timer. The timer keeps its value.
    ///
    /// - Throws: ``AcaiaError/notConnected`` when the scale is not connected.
    public func stopTimer() throws(AcaiaError) {
        try sendTimer(.stop)
    }

    /// Returns the timer to zero and to the ready state.
    ///
    /// - Throws: ``AcaiaError/notConnected`` when the scale is not connected.
    public func resetTimer() throws(AcaiaError) {
        try sendTimer(.reset)
    }

    /// Sets how often the scale reports the weight, the timer, and the battery level.
    ///
    /// A new connection starts with the intervals given to ``AcaiaCentral/connect(to:intervals:)``.
    /// Use this function to change them later. The scale does not confirm the command. The rates of ``weightUpdates``, ``timerUpdates``, and ``batteryUpdates`` show
    /// the result.
    ///
    /// - Parameter intervals: The intervals to ask for.
    /// - Throws: ``AcaiaError/notConnected`` when the scale is not connected.
    public func setEventIntervals(_ intervals: EventIntervals) throws(AcaiaError) {
        try send(.eventIntervals(intervals))
    }

    /// Asks the scale for its status.
    ///
    /// The scale answers with a status message, which ``statusUpdates`` and ``batteryUpdates``
    /// deliver.
    ///
    /// - Throws: ``AcaiaError/notConnected`` when the scale is not connected.
    public func requestStatus() throws(AcaiaError) {
        try send(.statusRequest)
    }

    /// Ends the connection. Disconnecting a disconnected scale does nothing.
    public func disconnect() async {
        await end(.requested)
    }

    // MARK: - Lifecycle

    /// Runs the connection sequence and returns when the scale is sending data.
    ///
    /// - Throws: ``AcaiaError/connectionLost`` when the scale does not answer, or
    ///   `CancellationError` when the task is cancelled. The link is closed when it throws.
    func start() async throws {
        guard phase == .idle else {
            throw AcaiaError.connectionFailed
        }
        phase = .connecting
        Log.session.info("starting session with \(name)")
        let effects = core.start(at: clock.now)
        await apply(effects)
        launchTasks()
        do {
            try await withTaskCancellationHandler {
                try await waitUntilReady()
            } onCancel: {
                Task { await self.end(.requested) }
            }
            // A cancellation that arrived just after the scale became ready has ended the session.
            // Throw, so that the caller never receives a scale that is already disconnected.
            try Task.checkCancellation()
        } catch {
            // The attempt failed or was cancelled. Return only once the link is closed. When the
            // session has already ended, this only waits for the link.
            await end(.requested)
            throw error
        }
    }

    /// Suspends until the connection sequence completes or fails.
    private func waitUntilReady() async throws {
        switch phase {
        case .connected:
            return
        case .idle, .disconnected:
            try Task.checkCancellation()
            throw AcaiaError.connectionLost
        case .connecting:
            try await withCheckedThrowingContinuation { readyContinuation = $0 }
        }
    }

    /// Starts the tasks that read from the link, write to it, and keep time.
    private func launchTasks() {
        let reader = Task { [weak self, link] in
            for await bytes in link.incoming {
                await self?.receive(bytes)
            }
            await self?.end(.connectionLost)
        }
        let writer = Task { [weak self, link, outgoing] in
            for await command in outgoing {
                let bytes = command.frame.bytes
                do {
                    try await self?.paceTimerCommand(command)
                } catch {
                    return // The session ended while the command waited.
                }
                do {
                    try await link.write(bytes)
                    await self?.recordTimerCommand(command)
                    await self?.publishSent(bytes)
                } catch {
                    await self?.writeFailed(command, error)
                    return
                }
            }
        }
        tasks = [reader, writer]
        launchTimekeeper()
    }

    /// Starts the task that keeps time, replacing the one that is running.
    private func launchTimekeeper() {
        timekeeper?.cancel()
        timekeeper = Task { [weak self, clock] in
            while let deadline = await self?.core.nextDeadline {
                do {
                    try await clock.sleep(until: deadline)
                } catch {
                    return // The session ended, or a newer task took over.
                }
                await self?.advance()
            }
        }
    }

    /// Ends the connection and tells every subscriber. Returns when the link is closed, also
    /// for a caller that arrives while another one is closing it.
    private func end(_ reason: DisconnectReason) async {
        if phase != .disconnected {
            tearDown(reason)
        }
        await closeTask?.value
    }

    /// Stops the session, tells every subscriber, and starts closing the link.
    private func tearDown(_ reason: DisconnectReason) {
        phase = .disconnected
        Log.session.info("session with \(name) ended: \(reason)")
        core.close()
        tasks.forEach { $0.cancel() }
        tasks = []
        timekeeper?.cancel()
        timekeeper = nil
        outbox.finish()
        states.send(.disconnected(reason))
        finishStreams()
        let error: any Error = reason == .requested ? CancellationError() : AcaiaError.connectionLost
        readyContinuation?.resume(throwing: error)
        readyContinuation = nil
        closeTask = Task { [link] in await link.close() }
    }

    /// Ends every update stream.
    private nonisolated func finishStreams() {
        [weights.finish, timers.finish, batteries.finish, statuses.finish, states.finish, packets.finish].forEach { $0() }
    }

    // MARK: - Session

    /// Queues a command from the application.
    private func send(_ command: Command) throws(AcaiaError) {
        guard phase == .connected else {
            throw .notConnected
        }
        Log.session.info("sending \(command) to \(name)")
        outbox.yield(command)
    }

    /// Delivers a written command frame to ``rawPackets``. It runs on the actor, like the
    /// delivery of received frames, so that the packets arrive in the order of their timestamps.
    private func publishSent(_ bytes: [UInt8]) {
        packets.send(RawPacket(direction: .sent, bytes: bytes))
    }

    /// Passes received bytes to the session.
    private func receive(_ bytes: [UInt8]) async {
        packets.send(RawPacket(direction: .received, bytes: bytes))
        let deadline = core.nextDeadline
        let effects = core.receive(bytes, at: clock.now)
        // A received frame only moves the deadlines later today. Should one ever bring the next
        // deadline forward, the timekeeper, asleep until the old one, starts again.
        if let deadline, let next = core.nextDeadline, next < deadline {
            launchTimekeeper()
        }
        await apply(effects)
    }

    /// Lets the session do the work that is due now.
    private func advance() async {
        let effects = core.advance(to: clock.now)
        await apply(effects)
    }

    /// Carries out what the session asks for.
    private func apply(_ effects: [SessionCore.Effect]) async {
        for effect in effects {
            switch effect {
            case .send(let command):
                outbox.yield(command)
            case .report(let event):
                await handle(event)
            }
        }
    }

    /// Publishes one event of the session.
    private func handle(_ event: SessionEvent) async {
        switch event {
        case .ready:
            becomeConnected()
        case .weight(let reading):
            weights.send(Weight(reading))
        case .timer(let reading):
            timers.send(ScaleTimer(reading))
        case .battery(let percent):
            publishBattery(percent)
        case .status(let reading):
            statuses.send(ScaleStatus(reading))
        case .frameRejected(let failure):
            Log.session.error("rejected a frame from \(name): \(failure)")
        case .lost:
            Log.session.error("\(name) stopped sending data")
            await end(.connectionLost)
        }
    }

    /// Marks the connection sequence as complete.
    private func becomeConnected() {
        guard phase == .connecting else {
            return
        }
        phase = .connected
        Log.session.info("\(name) is connected")
        states.send(.connected)
        readyContinuation?.resume()
        readyContinuation = nil
    }

    /// Publishes the battery level when it changed. A level above 100 % is reported as 100 %.
    private func publishBattery(_ percent: UInt8) {
        let level = min(Int(percent), ScaleStatus.fullBattery)
        guard level != lastBattery else {
            return
        }
        lastBattery = level
        batteries.send(level)
    }

    /// Waits until a timer command can be written, at least ``timerCommandSpacing`` after the
    /// previous one. Other commands do not wait.
    private func paceTimerCommand(_ command: Command) async throws {
        guard case .timer = command else {
            return
        }
        if let lastTimerCommand {
            try await clock.sleep(until: lastTimerCommand + Self.timerCommandSpacing + Self.clockStep)
        }
    }

    /// Notes when a timer command was written. The spacing counts from the end of the write, so
    /// that a write delayed after its wait cannot bring the next command closer.
    private func recordTimerCommand(_ command: Command) {
        if case .timer = command {
            lastTimerCommand = clock.now
        }
    }

    /// Queues a timer command, unless the scale has no timer.
    private func sendTimer(_ action: TimerAction) throws(AcaiaError) {
        guard phase == .connected else {
            throw .notConnected
        }
        guard hasTimer else {
            Log.session.info("\(name) has no timer, so the timer command \(action) is not sent")
            return
        }
        try send(core.timerCommand(action))
    }

    /// Ends the connection after a write failed.
    private func writeFailed(_ command: Command, _ error: any Error) async {
        Log.session.error("writing \(command) to \(name) failed: \(error)")
        await end(.connectionLost)
    }
}
