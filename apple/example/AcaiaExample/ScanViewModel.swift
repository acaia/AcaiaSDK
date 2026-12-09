import AcaiaSDK
import Foundation
import Observation

/// A connected scale, wrapped so that it can drive navigation.
struct ConnectedScale: Identifiable, Hashable {
    /// The connected scale.
    let scale: AcaiaScale

    var id: ObjectIdentifier {
        ObjectIdentifier(scale)
    }

    static func == (lhs: ConnectedScale, rhs: ConnectedScale) -> Bool {
        lhs.scale === rhs.scale
    }

    func hash(into hasher: inout Hasher) {
        hasher.combine(id)
    }
}

/// The state of the scan screen. Each step is started by the user: scanning, connecting,
/// opening a connected scale, and disconnecting.
///
/// The model owns the connections. A scale stays connected when its screen closes, until the
/// user disconnects it or the link drops.
@MainActor
@Observable
final class ScanViewModel {
    /// Where to look for scales.
    enum Source: String, CaseIterable, Identifiable {
        /// Real scales, over Bluetooth.
        case bluetooth = "Bluetooth"

        /// The simulated scale that is built into the SDK.
        case simulated = "Simulated"

        var id: Self { self }

        /// The source to start with: the simulated scale in the iOS Simulator, which has no
        /// Bluetooth, and real scales on a device or a Mac.
        static var initial: Source {
            #if targetEnvironment(simulator)
            .simulated
            #else
            .bluetooth
            #endif
        }
    }

    /// The connection state of a scale in the list.
    enum ConnectionStatus: Equatable {
        /// Not connected.
        case disconnected

        /// A connection attempt is in progress.
        case connecting

        /// Connected and sending data.
        case connected
    }

    /// The launch argument that makes the app scan and connect to the first scale it finds.
    static let autoConnectArgument = "--auto-connect"

    /// The launch argument that also opens the scale screen after `--auto-connect`.
    static let autoOpenArgument = "--auto-open"

    /// The launch argument that starts with the simulated scale, on any platform.
    static let simulatedArgument = "--simulated"

    /// Where to look for scales. Changing it stops the scan.
    var source = Source.initial {
        didSet {
            if source != oldValue {
                stopScan()
                removeDisconnectedScales()
            }
        }
    }

    /// Whether a scan is running.
    private(set) var isScanning = false

    /// The scales found by the scans, and the scales that are connected.
    private(set) var scales: [DiscoveredScale] = []

    /// The last error, as text for the user.
    private(set) var errorMessage: String?

    /// The scale whose screen is open. The screen clears it when it closes.
    var opened: ConnectedScale?

    /// The connected scales, by the identifier of the scale.
    private var connections: [UUID: AcaiaScale] = [:]

    /// The scales a connection attempt is in progress for.
    private var connecting: Set<UUID> = []

    /// The source each scale was found on, so that it is connected through the same central.
    @ObservationIgnored private var origins: [UUID: Source] = [:]

    /// One central per source, created when the source is first used. Creating the Bluetooth
    /// central later means the permission prompt appears only when Bluetooth is selected.
    @ObservationIgnored private var centrals: [Source: AcaiaCentral] = [:]

    /// The running scan.
    @ObservationIgnored private var scanTask: Task<Void, Never>?

    /// The launch arguments of the app.
    @ObservationIgnored private let arguments: [String]

    /// Creates the state of the scan screen.
    ///
    /// - Parameter arguments: The launch arguments of the app.
    init(arguments: [String] = ProcessInfo.processInfo.arguments) {
        self.arguments = arguments
        if arguments.contains(Self.simulatedArgument) {
            source = .simulated
        }
    }

    /// Starts the demonstration the launch arguments ask for, if any.
    func runLaunchArguments() {
        if arguments.contains(Self.autoConnectArgument), !isScanning {
            startScan()
        }
    }

    // MARK: - Step 1: scan

    /// Starts a scan when none is running, and stops the running one otherwise.
    func toggleScan() {
        if isScanning {
            stopScan()
        } else {
            startScan()
        }
    }

    /// Starts a scan on the selected source. Scales that are not connected leave the list.
    func startScan() {
        stopScan()
        removeDisconnectedScales()
        errorMessage = nil
        isScanning = true
        let source = source
        let central = central(for: source)
        scanTask = Task { [weak self] in
            do {
                for try await scale in central.scan() {
                    self?.found(scale, on: source)
                }
            } catch {
                self?.errorMessage = error.localizedDescription
            }
            // A scan that `stopScan()` cancelled has already been accounted for.
            if !Task.isCancelled {
                self?.isScanning = false
            }
        }
    }

    /// Stops the running scan. The scales found so far stay in the list.
    func stopScan() {
        scanTask?.cancel()
        scanTask = nil
        isScanning = false
    }

    // MARK: - Step 2: connect

    /// How often the app asks a scale to report: the weight every 0.1 seconds, the timer every
    /// 0.2 seconds, and the battery level every 20 seconds.
    static let eventIntervals = EventIntervals(weight: 0.1, timer: 0.2, battery: 20)

    /// The connection state of a scale in the list.
    func status(of scale: DiscoveredScale) -> ConnectionStatus {
        if connections[scale.id] != nil {
            return .connected
        }
        return connecting.contains(scale.id) ? .connecting : .disconnected
    }

    /// Connects to a scale. The scale stays connected until `disconnect(_:)` or a lost link.
    func connect(to scale: DiscoveredScale) async {
        guard status(of: scale) == .disconnected else {
            return
        }
        connecting.insert(scale.id)
        errorMessage = nil
        defer { connecting.remove(scale.id) }
        do {
            let central = central(for: origins[scale.id] ?? source)
            let connected = try await central.connect(to: scale, intervals: Self.eventIntervals)
            connections[scale.id] = connected
            watch(connected)
            if arguments.contains(Self.autoOpenArgument) {
                open(scale)
            }
        } catch {
            errorMessage = error.localizedDescription
        }
    }

    // MARK: - Step 3: open

    /// Shows the screen of a connected scale.
    func open(_ scale: DiscoveredScale) {
        guard let connected = connections[scale.id] else {
            return
        }
        opened = ConnectedScale(scale: connected)
    }

    // MARK: - Step 4: disconnect

    /// Disconnects a scale.
    ///
    /// - Parameter id: The identifier of the scale.
    func disconnect(_ id: UUID) async {
        guard let connected = connections[id] else {
            return
        }
        await connected.disconnect()
        connectionEnded(connected, wasLost: false)
    }

    // MARK: - Private

    /// Returns the central for a source, creating it at the first use.
    private func central(for source: Source) -> AcaiaCentral {
        if let central = centrals[source] {
            return central
        }
        let central = source == .simulated ? AcaiaCentral.simulated() : AcaiaCentral()
        centrals[source] = central
        return central
    }

    /// Adds a scale to the list, or updates it when it is already there.
    private func found(_ scale: DiscoveredScale, on source: Source) {
        origins[scale.id] = source
        if let index = scales.firstIndex(where: { $0.id == scale.id }) {
            scales[index] = scale
        } else {
            scales.append(scale)
        }
        if arguments.contains(Self.autoConnectArgument), connections.isEmpty, connecting.isEmpty {
            Task { await connect(to: scale) }
        }
    }

    /// Removes the scales that are neither connected nor connecting from the list.
    private func removeDisconnectedScales() {
        scales = scales.filter { status(of: $0) != .disconnected }
    }

    /// Follows the connection state of a scale, so that the list shows when the link drops.
    private func watch(_ scale: AcaiaScale) {
        Task { [weak self] in
            for await state in scale.connectionStates {
                if case .disconnected(let reason) = state {
                    self?.connectionEnded(scale, wasLost: reason == .connectionLost)
                }
            }
        }
    }

    /// Forgets a connection that ended.
    private func connectionEnded(_ scale: AcaiaScale, wasLost: Bool) {
        guard connections[scale.id] === scale else {
            return
        }
        connections[scale.id] = nil
        if wasLost {
            errorMessage = "The connection to \(scale.name) was lost."
        }
    }
}
