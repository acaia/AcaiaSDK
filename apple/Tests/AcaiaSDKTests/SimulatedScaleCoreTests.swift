import Foundation
import Testing

@testable import AcaiaSDK

/// Decodes what a simulated scale sends, the way an application would.
struct SimulatedScaleObserver {
    /// The weights received so far.
    private(set) var weights: [WeightReading] = []

    /// The timer readings received so far.
    private(set) var timers: [TimerReading] = []

    /// The battery levels received so far.
    private(set) var batteries: [UInt8] = []

    /// Finds frames in the notifications.
    private var assembler = FrameAssembler()

    /// Decodes the notifications of one step.
    mutating func observe(_ notifications: [[UInt8]]) {
        for bytes in notifications {
            let step = assembler.feeding(bytes)
            assembler = step.assembler
            for case .frame(let frame) in step.outputs {
                record(frame)
            }
        }
    }

    /// Records the content of one frame.
    private mutating func record(_ frame: Frame) {
        if frame.type == MessageType.status.rawValue {
            batteries += [StatusMessage.batteryPercent(in: frame.payload)].compactMap { $0 }
            return
        }
        for item in EventMessage.items(in: frame.payload, timerLength: .withState) {
            switch item {
            case .weight(let reading): weights.append(reading)
            case .timer(let reading): timers.append(reading)
            case .battery(let percent): batteries.append(percent)
            }
        }
    }
}

@Suite("SimulatedScaleCore")
struct SimulatedScaleCoreTests {
    /// A simulated scale that received the identify command at time 0.
    private func identifiedScale() -> SimulatedScaleCore {
        var scale = SimulatedScaleCore()
        scale.receive(Command.identify.frame.bytes, at: 0)
        return scale
    }

    /// Runs a scale from one time to another in steps of 10 ms and decodes what it sends.
    private func run(
        _ scale: inout SimulatedScaleCore,
        from start: Milliseconds,
        to end: Milliseconds
    ) -> SimulatedScaleObserver {
        var observer = SimulatedScaleObserver()
        for time in stride(from: start, through: end, by: 10) {
            observer.observe(scale.advance(to: time))
        }
        return observer
    }

    /// The scale sends nothing until it has received the identify command.
    @Test("Silent before identify")
    func silentBeforeIdentify() {
        var scale = SimulatedScaleCore()
        scale.receive(Command.heartbeat.frame.bytes, at: 0)
        #expect(scale.advance(to: 5_000).isEmpty)
        #expect(scale.receivedCommands == [.heartbeat])
    }

    /// After identify the scale sends an event every 100 ms and a status every second.
    @Test("Sends events every 100 ms and status every second")
    func sendsEventsAndStatus() {
        var scale = identifiedScale()
        let observed = run(&scale, from: 0, to: 3_000)
        #expect(observed.weights.count == 30)
        #expect(observed.timers.count == 30)
        #expect(observed.batteries == [87, 87, 87])
    }

    /// A status request is answered with a status message at once, not at the next full second.
    @Test("Status request is answered at once")
    func statusRequestIsAnswered() {
        var scale = identifiedScale()
        #expect(run(&scale, from: 0, to: 150).batteries == [87])
        scale.receive(Command.statusRequest.frame.bytes, at: 400)
        #expect(run(&scale, from: 400, to: 400).batteries == [87])
        #expect(scale.unrecognisedWriteCount == 0)
    }

    /// The weight follows the load, and is marked as changing only while it changes.
    @Test("Weight follows the load")
    func weightFollowsLoad() {
        var scale = identifiedScale()
        scale.setLoad(tenthsOfGram: 263)
        let observed = run(&scale, from: 0, to: 300)
        #expect(observed.weights.map(\.value) == [Decimal(string: "26.3"), Decimal(string: "26.3"), Decimal(string: "26.3")])
        #expect(observed.weights.map(\.isStable) == [true, true, true])
        scale.setLoad(tenthsOfGram: 300)
        let changed = run(&scale, from: 310, to: 500)
        #expect(changed.weights.map(\.isStable) == [false, true])
        #expect(changed.weights.allSatisfy { $0.unit == .grams })
    }

    /// Tare sets the current load as zero. A lighter load then reads negative.
    @Test("Tare zeroes the weight")
    func tareZeroesWeight() {
        var scale = identifiedScale()
        scale.setLoad(tenthsOfGram: 1_500)
        scale.receive(Command.tare.frame.bytes, at: 10)
        #expect(run(&scale, from: 10, to: 100).weights.map(\.value) == [0])
        scale.setLoad(tenthsOfGram: 1_000)
        let lighter = run(&scale, from: 110, to: 200).weights
        #expect(lighter.map(\.value) == [-50])
        #expect(lighter.map(\.isNegative) == [true])
    }

    /// The timer follows section 5.5 of the protocol for Onyx.
    @Test("Timer follows the Onyx rules")
    func timerRules() throws {
        var scale = identifiedScale()
        #expect(run(&scale, from: 0, to: 100).timers.last == TimerReading(minutes: 0, seconds: 0, tenths: 0, state: .ready))

        scale.receive(Command.timer(.start).frame.bytes, at: 100)
        scale.receive(Command.timer(.start).frame.bytes, at: 1_000) // No effect while running.
        let running = try #require(run(&scale, from: 110, to: 2_600).timers.last)
        #expect(running == TimerReading(minutes: 0, seconds: 2, tenths: 5, state: .running))

        scale.receive(Command.timer(.stop).frame.bytes, at: 2_700)
        scale.receive(Command.timer(.start).frame.bytes, at: 3_000) // Ignored while stopped.
        let stopped = try #require(run(&scale, from: 2_710, to: 5_000).timers.last)
        #expect(stopped == TimerReading(minutes: 0, seconds: 2, tenths: 6, state: .stopped))

        scale.receive(Command.timer(.reset).frame.bytes, at: 5_000)
        let reset = try #require(run(&scale, from: 5_010, to: 5_100).timers.last)
        #expect(reset == TimerReading(minutes: 0, seconds: 0, tenths: 0, state: .ready))
    }

    /// A long-running timer reports minutes and seconds.
    @Test("Timer reports minutes")
    func timerMinutes() throws {
        var scale = identifiedScale()
        scale.receive(Command.timer(.start).frame.bytes, at: 0)
        let reading = try #require(run(&scale, from: 125_000, to: 125_400).timers.last)
        #expect(reading == TimerReading(minutes: 2, seconds: 5, tenths: 4, state: .running))
    }

    /// A write that is not a whole known command frame is counted and otherwise ignored.
    @Test("Unrecognised writes are counted")
    func unrecognisedWrites() {
        var scale = SimulatedScaleCore()
        scale.receive([0xEF, 0xDD, 0x0A, 0x00], at: 0)
        scale.receive(Array(Command.tare.frame.bytes.dropLast()), at: 0)
        #expect(scale.unrecognisedWriteCount == 2)
        #expect(scale.receivedCommands.isEmpty)
        #expect(scale.advance(to: 1_000).isEmpty)
    }

    /// After a long pause the scale sends at most one second of missed events.
    @Test("Missed events are bounded")
    func missedEventsAreBounded() {
        var scale = identifiedScale()
        let burst = scale.advance(to: 60_000)
        #expect(burst.count == 12)
        #expect(scale.advance(to: 60_050).isEmpty)
        #expect(scale.advance(to: 60_100).count == 1)
    }

    /// The simulated pour is empty, then rises, then holds, and repeats.
    @Test("Simulated pour rises and holds", arguments: [
        (-5, 0), (0, 0), (2_000, 0), (7_000, 900), (12_000, 1_800), (19_999, 1_800), (20_000, 0), (27_000, 900),
    ])
    func simulatedPour(elapsed: Int, expected: Int) {
        #expect(SimulatedPour.load(at: elapsed) == expected)
    }

    /// The encoders used by the simulator produce payloads the decoders read back.
    @Test("Encoded payloads decode to the same items")
    func encodersRoundTrip() {
        let items: [EventItem] = [
            .weight(WeightReading(rawValue: 123_456, decimalPlaces: 2, isStable: false, isNegative: true)),
            .battery(percent: 42),
            .timer(TimerReading(minutes: 3, seconds: 59, tenths: 9, state: .stopped)),
        ]
        #expect(EventMessage.items(in: EventMessage.payload(of: items), timerLength: .withState) == items)
        let shortTimer: [EventItem] = [.timer(TimerReading(minutes: 1, seconds: 2, tenths: 3, state: nil))]
        #expect(EventMessage.items(in: EventMessage.payload(of: shortTimer), timerLength: .withoutState) == shortTimer)
        #expect(StatusMessage.batteryPercent(in: StatusMessage.payload(batteryPercent: 87)) == 87)
    }

    /// The weight interval changes how often the simulated scale sends event messages.
    @Test("Weight interval changes the event rate")
    func weightIntervalChangesEventRate() {
        var scale = SimulatedScaleCore()
        scale.receive(Command.identify.frame.bytes, at: 0)
        scale.receive(Command.eventIntervals(weight: 5, battery: 2, timer: 2).frame.bytes, at: 0)
        let isEvent = { (bytes: [UInt8]) in bytes[Frame.header.count] == MessageType.event.rawValue }
        let counts = stride(from: 500, through: 2_000, by: 500).map { scale.advance(to: $0).filter(isEvent).count }
        #expect(counts == [1, 1, 1, 1])
        #expect(scale.unrecognisedWriteCount == 0)
        #expect(scale.receivedCommands.last == .eventIntervals(weight: 5, battery: 2, timer: 2))
    }

    /// A timer command is recognised with any value of its counter.
    @Test("Timer command with a counter is recognised")
    func timerCommandWithCounter() {
        var scale = SimulatedScaleCore()
        scale.receive(Command.timer(.start, counter: 7).frame.bytes, at: 0)
        #expect(scale.unrecognisedWriteCount == 0)
        #expect(scale.receivedCommands == [.timer(.start, counter: 7)])
    }
}
