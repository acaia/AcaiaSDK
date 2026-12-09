import Foundation
import Testing

@testable import AcaiaSDK

/// A session and a simulated scale wired together and driven by a virtual clock.
///
/// Nothing here waits: time is a number that the test moves forward.
struct VirtualConnection {
    /// The step of the virtual clock.
    static let step: Milliseconds = 10

    /// The application side.
    private(set) var session = SessionCore(model: .onyx)

    /// The scale side.
    private(set) var scale = SimulatedScaleCore()

    /// Every event the session reported, with the time it was reported at.
    private(set) var events: [(time: Milliseconds, event: SessionEvent)] = []

    /// The current virtual time.
    private(set) var now: Milliseconds = 0

    /// When `false`, notifications from the scale are dropped, as if the scale went out of range.
    var isInRange = true

    /// Starts the session at time 0.
    init() {
        deliver(session.start(at: 0))
    }

    /// Moves the virtual clock forward, one step at a time.
    mutating func run(for duration: Milliseconds) {
        for _ in 0..<(duration / Self.step) {
            now += Self.step
            deliver(session.advance(to: now))
            let notifications = scale.advance(to: now)
            guard isInRange else {
                continue
            }
            for bytes in notifications {
                deliver(session.receive(bytes, at: now))
            }
        }
    }

    /// Queues a command as the application would, and delivers it to the scale.
    mutating func send(_ command: Command) {
        deliver([.send(command)])
    }

    /// Changes the load on the simulated scale.
    mutating func setLoad(tenthsOfGram: Int) {
        scale.setLoad(tenthsOfGram: tenthsOfGram)
    }

    /// Carries out the effects of the session.
    private mutating func deliver(_ effects: [SessionCore.Effect]) {
        for effect in effects {
            switch effect {
            case .send(let command): scale.receive(command.frame.bytes, at: now)
            case .report(let event): events.append((now, event))
            }
        }
    }
}

@Suite("Session with a simulated scale")
struct SimulationTests {
    /// The handshake completes, in the order and with the timing the protocol specifies.
    @Test("Connection sequence completes")
    func connectionSequence() throws {
        var connection = VirtualConnection()
        connection.run(for: 1_000)
        #expect(connection.scale.receivedCommands == [.identify, .notificationRequest])
        #expect(connection.scale.unrecognisedWriteCount == 0)
        let ready = try #require(connection.events.first { $0.event == .ready })
        #expect(ready.time == 150)
    }

    /// Over a minute the session keeps the connection alive and decodes every message.
    @Test("A minute of data without loss")
    func minuteOfData() {
        var connection = VirtualConnection()
        connection.setLoad(tenthsOfGram: 365)
        connection.run(for: 60_000)
        let events = connection.events.map(\.event)
        #expect(!events.contains(.lost))
        #expect(events.filter { if case .weight = $0 { true } else { false } }.count == 600)
        #expect(events.filter { if case .timer = $0 { true } else { false } }.count == 600)
        #expect(events.filter { $0 == .battery(percent: 87) }.count == 60)
        #expect(connection.scale.receivedCommands.contains(.heartbeat) == false)
        let expected = WeightReading(rawValue: 365, decimalPlaces: 1, isStable: true, isNegative: false)
        #expect(events.last { if case .weight = $0 { true } else { false } } == .weight(expected))
    }

    /// Tare and the timer commands reach the scale and their results come back.
    @Test("Tare and timer commands take effect")
    func commandsTakeEffect() throws {
        var connection = VirtualConnection()
        connection.setLoad(tenthsOfGram: 500)
        connection.run(for: 500)
        connection.send(.tare)
        connection.send(.timer(.start))
        connection.run(for: 3_000)
        connection.send(.timer(.stop))
        connection.run(for: 1_000)

        let events = connection.events.map(\.event)
        let weight = try #require(events.last { if case .weight = $0 { true } else { false } })
        #expect(weight == .weight(WeightReading(rawValue: 0, decimalPlaces: 1, isStable: true, isNegative: false)))
        let timer = try #require(events.last { if case .timer = $0 { true } else { false } })
        #expect(timer == .timer(TimerReading(minutes: 0, seconds: 3, tenths: 0, state: .stopped)))
    }

    /// A status request reaches the scale, and the status it answers with is reported.
    @Test("Status request is answered")
    func statusRequestIsAnswered() {
        var connection = VirtualConnection()
        connection.run(for: 500)
        connection.send(.statusRequest)
        connection.run(for: 100)
        let status = SessionEvent.status(StatusReading(batteryPercent: 87, unit: nil))
        #expect(connection.events.filter { $0.event == status }.map(\.time) == [100, 510])
        #expect(connection.scale.receivedCommands.last == .statusRequest)
    }

    /// When the scale goes silent, the session reports the loss 5 seconds after the last frame.
    @Test("Silence is detected after 5 seconds")
    func silenceIsDetected() throws {
        var connection = VirtualConnection()
        connection.run(for: 2_000)
        connection.isInRange = false
        connection.run(for: 10_000)
        let lost = try #require(connection.events.first { $0.event == .lost })
        #expect(lost.time == 7_000)
        #expect(connection.events.last?.event == .lost)
    }
}
