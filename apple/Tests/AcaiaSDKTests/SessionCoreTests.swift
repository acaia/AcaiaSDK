import Testing

@testable import AcaiaSDK

/// Frames a scale sends, built from payloads in the shared vectors.
enum SampleFrames {
    /// An event message with a stable weight of 2.6 g and a timer at zero in the ready state.
    static let event = Frame(
        type: MessageType.event.rawValue,
        payload: [0x0D, 0x05, 0x1A, 0x00, 0x00, 0x00, 0x01, 0x0C, 0x07, 0x00, 0x00, 0x00, 0x00]
    ).bytes

    /// A status message with a battery level of 100 %.
    static let status = Frame(type: MessageType.status.rawValue, payload: [0x03, 0x64, 0x01]).bytes

    /// The weight item of `event`.
    static let weight = WeightReading(rawValue: 26, decimalPlaces: 1, isStable: true, isNegative: false)

    /// The timer item of `event`.
    static let timer = TimerReading(minutes: 0, seconds: 0, tenths: 0, state: .ready)
}

@Suite("SessionCore")
struct SessionCoreTests {
    /// A session that has started at time 0.
    private func startedSession() -> SessionCore {
        var session = SessionCore(model: .onyx)
        _ = session.start(at: 0)
        return session
    }

    /// A session with a scale that gets the heartbeat, started at time 0.
    private func heartbeatSession(timing: SessionTiming = .standard) -> SessionCore {
        var session = SessionCore(model: .pearlOrLunar, sendsHeartbeat: true, timing: timing)
        _ = session.start(at: 0)
        return session
    }

    /// The connection sequence begins with the identify command.
    @Test("Start sends identify")
    func startSendsIdentify() {
        var session = SessionCore(model: .onyx)
        #expect(session.start(at: 0) == [.send(.identify)])
        #expect(session.start(at: 10).isEmpty)
    }

    /// A scale that needs the heartbeat gets one before the identify command.
    @Test("Start sends a heartbeat, then identify, to a scale that needs it")
    func startSendsHeartbeatAndIdentify() {
        var session = SessionCore(model: .pearlOrLunar, sendsHeartbeat: true)
        #expect(session.start(at: 0) == [.send(.heartbeat), .send(.identify)])
        #expect(session.start(at: 10).isEmpty)
    }

    /// The notification request follows 150 ms after identify, once.
    @Test("Notification request is sent after 150 ms")
    func notificationRequestAfterDelay() {
        var session = startedSession()
        #expect(session.nextDeadline == 150)
        #expect(session.advance(to: 149).isEmpty)
        #expect(session.advance(to: 150) == [.send(.notificationRequest)])
        #expect(session.advance(to: 151).isEmpty)
    }

    /// A scale that is not ready when the first identify command arrives gets it again: while
    /// no message has arrived, identify and the notification request are repeated every second.
    @Test("Identify is repeated until the scale answers")
    func identifyIsRepeatedUntilAnswer() {
        var session = startedSession()
        #expect(session.advance(to: 150) == [.send(.notificationRequest)])
        #expect(session.advance(to: 999).isEmpty)
        #expect(session.advance(to: 1_000) == [.send(.identify)])
        #expect(session.advance(to: 1_150) == [.send(.notificationRequest)])
        #expect(session.advance(to: 2_000) == [.send(.identify)])
        #expect(session.advance(to: 2_150) == [.send(.notificationRequest)])
        _ = session.receive(SampleFrames.event, at: 2_500)
        #expect(session.advance(to: 3_000).isEmpty)
        #expect(session.advance(to: 4_000).isEmpty)
    }

    /// The identify retry and the heartbeat run side by side on a scale that needs both.
    @Test("Identify is repeated alongside the heartbeat")
    func identifyIsRepeatedAlongsideHeartbeat() {
        var session = heartbeatSession()
        #expect(session.advance(to: 150) == [.send(.notificationRequest)])
        #expect(session.advance(to: 1_000) == [.send(.identify)])
        #expect(session.advance(to: 2_000) == [.send(.identify), .send(.heartbeat)])
        _ = session.receive(SampleFrames.event, at: 2_500)
        #expect(session.advance(to: 3_000) == [.send(.notificationRequest), .report(.ready)])
        #expect(session.advance(to: 4_000) == [.send(.heartbeat)])
    }

    /// A scale that answers the first identify command is not sent another.
    @Test("Identify is sent once to a scale that answers")
    func identifyIsSentOnceWhenAnswered() {
        var session = startedSession()
        _ = session.advance(to: 150)
        _ = session.receive(SampleFrames.status, at: 300)
        #expect(session.advance(to: 1_000).isEmpty)
        #expect(session.nextDeadline == 5_300)
    }

    /// An event message with one 3-byte timer item.
    private static func timerEvent(_ minutes: UInt8, _ seconds: UInt8, _ tenths: UInt8) -> [UInt8] {
        Frame(type: MessageType.event.rawValue, payload: [0x05, 0x07, minutes, seconds, tenths]).bytes
    }

    /// A timer event of the session for a 3-byte timer item.
    private static func timer(_ minutes: UInt8, _ seconds: UInt8, _ tenths: UInt8) -> SessionCore.Effect {
        .report(.timer(TimerReading(minutes: minutes, seconds: seconds, tenths: tenths, state: nil)))
    }

    /// Seen on a Pearl: after every reset the scale sends `00 00 02`, whatever value the timer
    /// had. The reading is reported as zero until the timer value changes.
    @Test("Tenths left over after a reset are reported as zero")
    func tenthsLeftAfterResetAreZero() {
        var session = SessionCore(model: .pearl)
        _ = session.start(at: 0)
        #expect(session.receive(Self.timerEvent(0, 9, 2), at: 100).contains(Self.timer(0, 9, 2)))
        _ = session.timerCommand(.reset)
        // The scale has not acted on the command yet.
        #expect(session.receive(Self.timerEvent(0, 9, 2), at: 200) == [Self.timer(0, 9, 2)])
        #expect(session.receive(Self.timerEvent(0, 0, 2), at: 300) == [Self.timer(0, 0, 0)])
        #expect(session.receive(Self.timerEvent(0, 0, 2), at: 400) == [Self.timer(0, 0, 0)])
        _ = session.timerCommand(.start)
        #expect(session.receive(Self.timerEvent(0, 0, 2), at: 500) == [Self.timer(0, 0, 0)])
        #expect(session.receive(Self.timerEvent(0, 0, 4), at: 600) == [Self.timer(0, 0, 4)])
        #expect(session.receive(Self.timerEvent(0, 0, 2), at: 700) == [Self.timer(0, 0, 2)])
    }

    /// Without a reset command, a timer in its first second is reported as it is.
    @Test("A timer below one second is reported as it is without a reset")
    func firstSecondWithoutReset() {
        var session = SessionCore(model: .pearl)
        _ = session.start(at: 0)
        _ = session.timerCommand(.start)
        #expect(session.receive(Self.timerEvent(0, 0, 2), at: 100).contains(Self.timer(0, 0, 2)))
        #expect(session.receive(Self.timerEvent(0, 0, 2), at: 200) == [Self.timer(0, 0, 2)])
    }

    /// The notification request of the connection sequence carries the intervals asked for.
    @Test("Connection sequence asks for the given intervals")
    func notificationRequestCarriesIntervals() {
        let intervals = EventIntervals(weight: 0.1, timer: 0.2, battery: 20)
        var session = SessionCore(model: .onyx, intervals: intervals)
        _ = session.start(at: 0)
        #expect(session.advance(to: 150) == [.send(.eventIntervals(weight: 1, battery: 2, timer: 2))])
    }

    /// A heartbeat is sent every 2 seconds while frames keep arriving.
    @Test("Heartbeat repeats every 2 seconds")
    func heartbeatRepeats() {
        var session = heartbeatSession()
        _ = session.advance(to: 150)
        let sent = stride(from: 200, through: 10_000, by: 100).flatMap { time in
            session.receive(SampleFrames.event, at: time) + session.advance(to: time)
        }
        let heartbeats = sent.filter { $0 == .send(.heartbeat) }
        #expect(heartbeats.count == 5)
        #expect(!sent.contains(.report(.lost)))
    }

    /// A scale that needs no heartbeat never gets one, and stays connected while frames arrive.
    @Test("No heartbeat is sent to a scale that needs none")
    func noHeartbeat() {
        var session = startedSession()
        _ = session.advance(to: 150)
        let sent = stride(from: 200, through: 10_000, by: 100).flatMap { time in
            session.receive(SampleFrames.event, at: time) + session.advance(to: time)
        }
        #expect(!sent.contains(.send(.heartbeat)))
        #expect(!sent.contains(.report(.lost)))
        #expect(session.nextDeadline == 15_000)
    }

    /// A heartbeat that is sent late is followed by the next one a full interval later.
    @Test("A late heartbeat does not cause a burst")
    func lateHeartbeat() {
        var session = heartbeatSession()
        _ = session.receive(SampleFrames.event, at: 4_900)
        #expect(session.advance(to: 4_900) == [.send(.notificationRequest), .send(.heartbeat), .report(.ready)])
        #expect(session.advance(to: 4_901).isEmpty)
        #expect(session.nextDeadline == 6_900)
    }

    /// Ready is reported once, when the request has been sent and a frame has arrived.
    @Test("Ready needs the notification request and a frame")
    func readyAfterRequestAndFrame() {
        var session = startedSession()
        _ = session.advance(to: 150)
        let effects = session.receive(SampleFrames.event, at: 200)
        #expect(effects == [
            .report(.ready), .report(.weight(SampleFrames.weight)), .report(.timer(SampleFrames.timer)),
        ])
        #expect(!session.receive(SampleFrames.event, at: 300).contains(.report(.ready)))
    }

    /// A frame that arrives before the notification request still counts. Onyx sends early.
    @Test("A frame before the notification request counts towards ready")
    func earlyFrameCounts() {
        var session = startedSession()
        let early = session.receive(SampleFrames.event, at: 50)
        #expect(early == [.report(.weight(SampleFrames.weight)), .report(.timer(SampleFrames.timer))])
        #expect(session.advance(to: 150) == [.send(.notificationRequest), .report(.ready)])
    }

    /// A model without a timer state byte reports the timer without a state, and the battery
    /// level from a battery item.
    @Test("Timer item without a state byte, followed by a battery item")
    func timerWithoutStateAndBatteryItem() {
        var session = SessionCore(model: .pearlS)
        _ = session.start(at: 0)
        let payload: [UInt8] = [0x07, 0x07, 0x01, 0x02, 0x03, 0x06, 0x50]
        let frame = Frame(type: MessageType.event.rawValue, payload: payload).bytes
        let timer = TimerReading(minutes: 1, seconds: 2, tenths: 3, state: nil)
        #expect(session.receive(frame, at: 10) == [.report(.timer(timer)), .report(.battery(percent: 80))])
    }

    /// A weight item with the value 1234, one decimal place, stable and positive.
    private static let weightFrame = Frame(
        type: MessageType.event.rawValue,
        payload: [0x08, 0x05, 0xD2, 0x04, 0x00, 0x00, 0x01, 0x00]
    ).bytes

    /// A status message with a battery level of 90 % and the given unit byte.
    private static func statusFrame(unit: UInt8) -> [UInt8] {
        Frame(type: MessageType.status.rawValue, payload: [0x03, 0x5A, unit]).bytes
    }

    /// The effects of a status message with a battery level of 90 % and the given unit.
    private static func statusEffects(unit: WeightUnit?) -> [SessionCore.Effect] {
        [.report(.battery(percent: 90)), .report(.status(StatusReading(batteryPercent: 90, unit: unit)))]
    }

    /// The reading of `weightFrame` with the given number of decimal places.
    private static func reading(decimalPlaces: UInt8) -> SessionCore.Effect {
        .report(.weight(WeightReading(rawValue: 1234, decimalPlaces: decimalPlaces, isStable: true, isNegative: false)))
    }

    /// Cinco and Pyxis send a wrong number of decimal places. The unit of the last status
    /// message gives the right one: 2 for grams, 4 for ounces. Before a status message, grams.
    @Test("Weight decimal places follow the status unit", arguments: [ScaleModel.cinco, .pyxis])
    func weightDecimalsFollowStatusUnit(_ model: ScaleModel) {
        var session = SessionCore(model: model)
        _ = session.start(at: 0)
        #expect(session.receive(Self.weightFrame, at: 10) == [Self.reading(decimalPlaces: 2)])
        #expect(session.receive(Self.statusFrame(unit: 5), at: 20) == Self.statusEffects(unit: .ounces))
        #expect(session.receive(Self.weightFrame, at: 30) == [Self.reading(decimalPlaces: 4)])
        #expect(session.receive(Self.statusFrame(unit: 2), at: 40) == Self.statusEffects(unit: .grams))
        #expect(session.receive(Self.weightFrame, at: 50) == [Self.reading(decimalPlaces: 2)])
    }

    /// Every other model keeps the decimal places of the weight item.
    @Test("Other models keep the decimal places of the weight item", arguments: [ScaleModel.pearlS, .umbra, .onyx])
    func otherModelsKeepDecimals(_ model: ScaleModel) {
        var session = SessionCore(model: model)
        _ = session.start(at: 0)
        _ = session.receive(Self.statusFrame(unit: 5), at: 10)
        #expect(session.receive(Self.weightFrame, at: 20) == [Self.reading(decimalPlaces: 1)])
    }

    /// A status message reports the battery level and the status. Onyx reports no unit.
    @Test("Status message reports the battery level and the status")
    func statusReportsBattery() {
        var session = startedSession()
        let status = StatusReading(batteryPercent: 100, unit: nil)
        #expect(session.receive(SampleFrames.status, at: 10) == [.report(.battery(percent: 100)), .report(.status(status))])
    }

    /// Cosmo, Pyxis2, and Umbra hold the unit at byte 4 of the status message, not at byte 2.
    @Test("Status unit is read at byte 4", arguments: [ScaleModel.cosmo, .pyxis2, .umbra, .other])
    func statusUnitAtByteFour(_ model: ScaleModel) {
        var session = SessionCore(model: model)
        _ = session.start(at: 0)
        let frame = Frame(type: MessageType.status.rawValue, payload: [0x05, 0x5A, 0x02, 0x01, 0x05]).bytes
        #expect(session.receive(frame, at: 10) == Self.statusEffects(unit: .ounces))
    }

    /// A timer message from the scale, with the given action byte.
    private static func timerMessage(_ action: UInt8) -> [UInt8] {
        Frame(type: MessageType.timer.rawValue, payload: [0x09, action]).bytes
    }

    /// An event message with a timer item of 3 bytes: 0 minutes, 8.5 seconds.
    private static let shortTimerEvent = Frame(
        type: MessageType.event.rawValue,
        payload: [0x05, 0x07, 0x00, 0x08, 0x05]
    ).bytes

    /// The timer item of `shortTimerEvent`, with a state.
    private static func shortTimer(_ state: TimerState?) -> SessionCore.Effect {
        .report(.timer(TimerReading(minutes: 0, seconds: 8, tenths: 5, state: state)))
    }

    /// The counter of the timer command goes up by one with each command and wraps around.
    @Test("Timer commands carry a counter")
    func timerCommandsCarryCounter() {
        var session = startedSession()
        #expect(session.timerCommand(.start) == .timer(.start, counter: 0))
        #expect(session.timerCommand(.stop) == .timer(.stop, counter: 1))
        #expect(session.timerCommand(.reset) == .timer(.reset, counter: 2))
        for _ in 3..<255 {
            _ = session.timerCommand(.start)
        }
        #expect(session.timerCommand(.start) == .timer(.start, counter: 255))
        #expect(session.timerCommand(.start) == .timer(.start, counter: 0))
    }

    /// On Pyxis2 the timer message gives the state, which the timer items then carry.
    @Test("Pyxis2 timer message sets the timer state")
    func timerMessageSetsState() {
        var session = SessionCore(model: .pyxis2)
        _ = session.start(at: 0)
        #expect(session.receive(Self.shortTimerEvent, at: 10) == [Self.shortTimer(nil)])
        #expect(session.receive(Self.timerMessage(0x00), at: 20) == [Self.shortTimer(.running)])
        #expect(session.receive(Self.shortTimerEvent, at: 30) == [Self.shortTimer(.running)])
        #expect(session.receive(Self.timerMessage(0x02), at: 40) == [Self.shortTimer(.stopped)])
        #expect(session.receive(Self.shortTimerEvent, at: 50) == [Self.shortTimer(.stopped)])
        let zero = TimerReading(minutes: 0, seconds: 0, tenths: 0, state: .ready)
        #expect(session.receive(Self.timerMessage(0x01), at: 60) == [.report(.timer(zero))])
    }

    /// Before any timer item, a started or stopped message has no value to report. The next
    /// timer item carries the state.
    @Test("Pyxis2 timer message before the first timer item")
    func timerMessageBeforeTimerItem() {
        var session = SessionCore(model: .pyxis2)
        _ = session.start(at: 0)
        #expect(session.receive(Self.timerMessage(0x00), at: 10).isEmpty)
        #expect(session.receive(Self.shortTimerEvent, at: 20) == [Self.shortTimer(.running)])
    }

    /// The scale sends a timer message for a change made on the scale, so a command from the
    /// application makes the state unknown until the scale reports again.
    @Test("A timer command makes the Pyxis2 timer state unknown")
    func timerCommandClearsState() {
        var session = SessionCore(model: .pyxis2)
        _ = session.start(at: 0)
        _ = session.receive(Self.timerMessage(0x00), at: 10)
        _ = session.timerCommand(.stop)
        #expect(session.receive(Self.shortTimerEvent, at: 20) == [Self.shortTimer(nil)])
        #expect(session.receive(Self.timerMessage(0x02), at: 30) == [Self.shortTimer(.stopped)])
    }

    /// A timer message with an action this SDK does not know changes nothing.
    @Test("Unknown action in a timer message is ignored")
    func unknownTimerAction() {
        var session = SessionCore(model: .pyxis2)
        _ = session.start(at: 0)
        _ = session.receive(Self.timerMessage(0x00), at: 10)
        #expect(session.receive(Self.timerMessage(0x7F), at: 20).isEmpty)
        #expect(session.receive(Self.shortTimerEvent, at: 30) == [Self.shortTimer(.running)])
    }

    /// Only Pyxis2 sends the timer message. On another model it reports nothing, and it
    /// still counts as a frame from the scale.
    @Test("Timer message is ignored on other models", arguments: [ScaleModel.pearl, .lunar, .onyx, .umbra])
    func timerMessageOnOtherModels(_ model: ScaleModel) {
        var session = SessionCore(model: model)
        _ = session.start(at: 0)
        _ = session.advance(to: 150)
        #expect(session.receive(Self.timerMessage(0x00), at: 200) == [.report(.ready)])
        // The frame resets the liveness check and ends the identify retries.
        #expect(session.nextDeadline == 5_200)
    }

    /// A frame split over two notifications is decoded when the second part arrives.
    @Test("A frame can arrive in parts")
    func frameInParts() {
        var session = startedSession()
        let split = SampleFrames.event.count / 2
        #expect(session.receive(Array(SampleFrames.event[..<split]), at: 10).isEmpty)
        #expect(session.receive(Array(SampleFrames.event[split...]), at: 20).count == 2)
    }

    /// A frame with a wrong checksum is reported and does not keep the connection alive.
    @Test("A rejected frame is reported and does not count as data")
    func rejectedFrame() {
        var session = startedSession()
        let corrupted = SampleFrames.event.dropLast() + [0x00]
        #expect(session.receive(Array(corrupted), at: 4_000) == [.report(.frameRejected(.checksumMismatch))])
        #expect(session.advance(to: 5_000) == [.report(.lost)])
    }

    /// The connection counts as lost after 5 seconds without a valid frame.
    @Test("Lost after 5 seconds without a frame")
    func lostAfterSilence() {
        var session = startedSession()
        _ = session.receive(SampleFrames.event, at: 1_000)
        #expect(!session.advance(to: 5_999).contains(.report(.lost)))
        #expect(session.advance(to: 6_000) == [.report(.lost)])
        #expect(session.nextDeadline == nil)
        #expect(session.advance(to: 7_000).isEmpty)
        #expect(session.receive(SampleFrames.event, at: 7_000).isEmpty)
    }

    /// The next deadline is the earliest of the request, the next identify, the heartbeat, and
    /// the liveness check.
    @Test("Next deadline is the earliest pending work")
    func nextDeadline() {
        var session = SessionCore(model: .pearlOrLunar, sendsHeartbeat: true)
        #expect(session.nextDeadline == nil)
        _ = session.start(at: 1_000)
        #expect(session.nextDeadline == 1_150)
        _ = session.advance(to: 1_150)
        #expect(session.nextDeadline == 2_000)
        _ = session.receive(SampleFrames.event, at: 1_500)
        #expect(session.nextDeadline == 3_000)
        _ = session.advance(to: 3_000)
        #expect(session.nextDeadline == 5_000)
        _ = session.advance(to: 5_000)
        #expect(session.nextDeadline == 6_500)
    }

    /// A session that is not active ignores input.
    @Test("An idle or closed session produces no effects")
    func inactiveSession() {
        var idle = SessionCore(model: .onyx)
        #expect(idle.receive(SampleFrames.event, at: 0).isEmpty)
        #expect(idle.advance(to: 10_000).isEmpty)
        var closed = startedSession()
        closed.close()
        #expect(closed.receive(SampleFrames.event, at: 10).isEmpty)
        #expect(closed.advance(to: 150).isEmpty)
        #expect(closed.nextDeadline == nil)
    }

    /// Shorter time constants are honoured.
    @Test("Timing can be replaced")
    func customTiming() {
        let timing = SessionTiming(heartbeatInterval: 40, notificationRequestDelay: 10, livenessTimeout: 100)
        var session = heartbeatSession(timing: timing)
        #expect(session.advance(to: 10) == [.send(.notificationRequest)])
        #expect(session.advance(to: 40) == [.send(.heartbeat)])
        #expect(session.advance(to: 100) == [.report(.lost)])
    }
}
