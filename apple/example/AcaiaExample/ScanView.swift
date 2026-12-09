import AcaiaSDK
import SwiftUI

/// The first screen. Each step has its own control: Scan and Stop, Connect, Open, and Disconnect.
/// The list shows the connection state of every scale.
struct ScanView: View {
    /// The state of the screen.
    @State private var model = ScanViewModel()

    var body: some View {
        NavigationStack {
            List {
                sourceSection
                scanSection
                scalesSection
                if let message = model.errorMessage {
                    Section {
                        Label(message, systemImage: "exclamationmark.triangle.fill")
                            .foregroundStyle(.red)
                    }
                }
            }
            .navigationTitle("Acaia Scales")
            .onAppear { model.runLaunchArguments() }
            .navigationDestination(item: $model.opened) { connected in
                ScaleView(scale: connected.scale) {
                    await model.disconnect(connected.scale.id)
                }
            }
        }
    }

    /// The choice between real scales and the simulated one.
    private var sourceSection: some View {
        Section {
            Picker("Source", selection: $model.source) {
                ForEach(ScanViewModel.Source.allCases) { source in
                    Text(source.rawValue).tag(source)
                }
            }
            .pickerStyle(.segmented)
        } footer: {
            Text(
                model.source == .simulated
                    ? "A simulated Onyx that is built into the SDK. No hardware is needed."
                    : "Real scales in range. Wake the scale if it does not appear."
            )
        }
    }

    /// The button that starts and stops the scan.
    private var scanSection: some View {
        Section {
            Button {
                model.toggleScan()
            } label: {
                HStack {
                    Label(
                        model.isScanning ? "Stop" : "Scan",
                        systemImage: model.isScanning ? "stop.fill" : "dot.radiowaves.left.and.right"
                    )
                    Spacer()
                    if model.isScanning {
                        ProgressView()
                    }
                }
            }
            .foregroundStyle(model.isScanning ? Color.red : Color.accentColor)
        }
    }

    /// The scales found so far, each with its connection state and its controls.
    private var scalesSection: some View {
        Section("Scales") {
            if model.scales.isEmpty {
                Text(model.isScanning ? "Scanning…" : "Press Scan to look for scales.")
                    .foregroundStyle(.secondary)
            }
            ForEach(model.scales) { scale in
                ScaleRow(
                    scale: scale,
                    status: model.status(of: scale),
                    connect: { Task { await model.connect(to: scale) } },
                    open: { model.open(scale) },
                    disconnect: { Task { await model.disconnect(scale.id) } }
                )
            }
        }
    }
}

/// One scale in the list: its name, its connection state, and the controls for the next step.
private struct ScaleRow: View {
    /// The scale to show.
    let scale: DiscoveredScale

    /// The connection state of the scale.
    let status: ScanViewModel.ConnectionStatus

    /// Connects to the scale.
    let connect: () -> Void

    /// Opens the screen of the scale.
    let open: () -> Void

    /// Disconnects the scale.
    let disconnect: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack {
                Text(scale.name).font(.headline)
                Spacer()
                statusLabel
            }
            HStack(spacing: 10) {
                if let rssi = scale.rssi {
                    Text("\(rssi) dBm").font(.caption).foregroundStyle(.secondary)
                }
                Spacer()
                controls
            }
        }
        .padding(.vertical, 4)
        // Borderless buttons are tapped one by one. Otherwise a tap on the row presses them all.
        .buttonStyle(.borderless)
    }

    /// The connection state as a coloured dot and a word.
    private var statusLabel: some View {
        HStack(spacing: 6) {
            Circle().fill(statusColor).frame(width: 8, height: 8)
            Text(statusText).font(.subheadline).foregroundStyle(.secondary)
        }
        .accessibilityElement(children: .combine)
    }

    /// The controls for the step that comes next.
    @ViewBuilder private var controls: some View {
        switch status {
        case .disconnected:
            Button("Connect", action: connect)
        case .connecting:
            ProgressView()
        case .connected:
            Button("Open", action: open)
            Button("Disconnect", role: .destructive, action: disconnect)
        }
    }

    /// The word for the connection state.
    private var statusText: String {
        switch status {
        case .disconnected: "Not connected"
        case .connecting: "Connecting…"
        case .connected: "Connected"
        }
    }

    /// The colour for the connection state.
    private var statusColor: Color {
        switch status {
        case .disconnected: .gray
        case .connecting: .orange
        case .connected: .green
        }
    }
}

#Preview {
    ScanView()
}
