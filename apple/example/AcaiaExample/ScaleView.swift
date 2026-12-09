import AcaiaSDK
import SwiftUI

/// The screen for one connected scale: weight, timer, battery level, status, the weight
/// interval, the commands, and the raw data log.
///
/// Closing the screen does not disconnect the scale. The Disconnect button does.
struct ScaleView: View {
    /// The state of the screen.
    @State private var model: ScaleViewModel

    /// Closes the screen.
    @Environment(\.dismiss) private var dismiss

    /// Disconnects the scale.
    private let disconnect: () async -> Void

    /// Where the Disconnect button goes: the trailing end of the navigation bar on iOS, and the
    /// window toolbar on macOS.
    private static var disconnectPlacement: ToolbarItemPlacement {
        #if os(iOS)
        .topBarTrailing
        #else
        .primaryAction
        #endif
    }

    /// Creates the screen for a connected scale.
    ///
    /// - Parameters:
    ///   - scale: The connected scale.
    ///   - disconnect: Disconnects the scale. Called when the user presses Disconnect.
    init(scale: AcaiaScale, disconnect: @escaping () async -> Void) {
        _model = State(initialValue: ScaleViewModel(scale: scale))
        self.disconnect = disconnect
    }

    var body: some View {
        VStack(spacing: 20) {
            weightSection
            Divider()
            timerSection
            statusSection
            intervalSection
            RawDataLog(lines: model.log, isPaused: $model.isLogPaused, clear: model.clearLog)
            if let message = model.errorMessage {
                Text(message).font(.footnote).foregroundStyle(.red)
            }
            Button {
                Task { await model.tare() }
            } label: {
                Text("Tare").frame(maxWidth: .infinity)
            }
            .buttonStyle(.borderedProminent)
            .controlSize(.large)
        }
        .padding()
        .navigationTitle(model.name)
        #if os(iOS)
        .navigationBarTitleDisplayMode(.inline)
        #endif
        .toolbar {
            ToolbarItem(placement: Self.disconnectPlacement) {
                Button("Disconnect", role: .destructive) {
                    Task {
                        await disconnect()
                        dismiss()
                    }
                }
            }
        }
        .task { await model.observeWeight() }
        .task { await model.observeTimer() }
        .task { await model.observeBattery() }
        .task { await model.observeStatus() }
        .task { await model.observeConnection() }
        .task { await model.observeRawPackets() }
        .alert("Disconnected", isPresented: $model.connectionWasLost) {
            Button("OK") { dismiss() }
        } message: {
            Text("The connection to the scale was lost.")
        }
    }

    /// The weight, its unit, and whether it has settled.
    private var weightSection: some View {
        VStack(spacing: 8) {
            HStack(alignment: .firstTextBaseline, spacing: 6) {
                Text(model.weightText)
                    .font(.system(size: 64, weight: .semibold, design: .rounded))
                    .monospacedDigit()
                    .minimumScaleFactor(0.5)
                    .lineLimit(1)
                Text(model.unitText)
                    .font(.title)
                    .foregroundStyle(.secondary)
            }
            HStack(spacing: 16) {
                StabilityLabel(isStable: model.weight?.isStable)
                BatteryLabel(percent: model.battery)
            }
            .font(.subheadline)
        }
        .padding(.top, 8)
        .accessibilityElement(children: .combine)
    }

    /// The timer and its three commands.
    private var timerSection: some View {
        VStack(spacing: 16) {
            Text(model.timerText)
                .font(.system(size: 36, weight: .medium, design: .rounded))
                .monospacedDigit()
            HStack(spacing: 12) {
                timerButton("Start", systemImage: "play.fill", isEnabled: model.canStartTimer) {
                    await model.startTimer()
                }
                timerButton("Stop", systemImage: "stop.fill", isEnabled: model.canStopTimer) {
                    await model.stopTimer()
                }
                timerButton("Reset", systemImage: "arrow.counterclockwise", isEnabled: model.canResetTimer) {
                    await model.resetTimer()
                }
            }
        }
    }

    /// The latest status of the scale, and the command that asks for a new one.
    private var statusSection: some View {
        HStack {
            Text(model.statusText).foregroundStyle(.secondary)
            Spacer()
            Button("Read status") {
                Task { await model.requestStatus() }
            }
        }
        .font(.subheadline)
    }

    /// How often the scale reports the weight and the timer, and the command that changes it.
    private var intervalSection: some View {
        VStack(spacing: 8) {
            intervalPicker("Weight every", \.weight)
            intervalPicker("Timer every", \.timer)
        }
        .font(.subheadline)
    }

    /// One row of interval choices. A choice sends all the intervals with this one changed.
    private func intervalPicker(_ title: String, _ interval: WritableKeyPath<EventIntervals, TimeInterval>) -> some View {
        let selection = Binding(
            get: { model.intervals[keyPath: interval] },
            set: { seconds in
                var intervals = model.intervals
                intervals[keyPath: interval] = seconds
                Task { await model.setIntervals(intervals) }
            }
        )
        return HStack {
            Text(title).foregroundStyle(.secondary)
            Picker(title, selection: selection) {
                ForEach(ScaleViewModel.intervalChoices, id: \.self) { seconds in
                    Text(seconds.formatted(.number.precision(.fractionLength(1))) + " s").tag(seconds)
                }
            }
            .pickerStyle(.segmented)
        }
    }

    /// One timer command.
    private func timerButton(
        _ title: String,
        systemImage: String,
        isEnabled: Bool,
        action: @escaping () async -> Void
    ) -> some View {
        Button {
            Task { await action() }
        } label: {
            Label(title, systemImage: systemImage).frame(maxWidth: .infinity)
        }
        .buttonStyle(.bordered)
        .disabled(!isEnabled)
    }
}

/// The raw data log: every packet written to the scale (TX) and received from it (RX), as
/// hexadecimal bytes. It follows the newest line unless it is paused.
private struct RawDataLog: View {
    /// The lines to show, oldest first.
    let lines: [LoggedPacket]

    /// Whether the log is paused.
    @Binding var isPaused: Bool

    /// Empties the log.
    let clear: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 16) {
                Text("Raw data").font(.subheadline.weight(.semibold))
                Spacer()
                Button(isPaused ? "Resume" : "Pause") { isPaused.toggle() }
                Button("Clear", action: clear)
            }
            .font(.footnote)
            ScrollViewReader { proxy in
                ScrollView {
                    LazyVStack(alignment: .leading, spacing: 3) {
                        ForEach(lines) { line in
                            RawDataLine(line: line).id(line.id)
                        }
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(8)
                }
                .onChange(of: lines.last?.id) { _, newest in
                    if let newest {
                        proxy.scrollTo(newest, anchor: .bottom)
                    }
                }
            }
            .frame(maxHeight: .infinity)
            .background(.background.secondary, in: RoundedRectangle(cornerRadius: 10))
        }
    }
}

/// One line of the raw data log: time, direction, and bytes.
private struct RawDataLine: View {
    /// The line to show.
    let line: LoggedPacket

    var body: some View {
        HStack(alignment: .firstTextBaseline, spacing: 6) {
            Text(line.time).foregroundStyle(.secondary)
            Text(line.isSent ? "TX" : "RX")
                .fontWeight(.bold)
                .foregroundStyle(line.isSent ? Color.accentColor : Color.green)
            Text(line.hex).textSelection(.enabled)
        }
        .font(.system(size: 10, design: .monospaced))
        .accessibilityElement(children: .combine)
        .accessibilityLabel("\(line.isSent ? "Sent" : "Received") at \(line.time): \(line.hex)")
    }
}

/// Shows whether the weight has settled.
private struct StabilityLabel: View {
    /// Whether the weight has settled, or `nil` before the first reading.
    let isStable: Bool?

    var body: some View {
        switch isStable {
        case true?:
            Label("Stable", systemImage: "checkmark.circle.fill").foregroundStyle(.green)
        case false?:
            Label("Measuring", systemImage: "circle.dotted").foregroundStyle(.orange)
        case nil:
            Label("Waiting for the scale", systemImage: "hourglass").foregroundStyle(.secondary)
        }
    }
}

/// Shows the battery level.
private struct BatteryLabel: View {
    /// The battery level in percent, or `nil` before the first reading.
    let percent: Int?

    var body: some View {
        if let percent {
            Label("\(percent)%", systemImage: symbol(for: percent))
                .labelStyle(.titleAndIcon)
                .foregroundStyle(.secondary)
                .accessibilityLabel("Battery \(percent) percent")
        }
    }

    /// The battery symbol closest to a level.
    private func symbol(for percent: Int) -> String {
        switch percent {
        case 88...: "battery.100percent"
        case 63...: "battery.75percent"
        case 38...: "battery.50percent"
        case 13...: "battery.25percent"
        default: "battery.0percent"
        }
    }
}
