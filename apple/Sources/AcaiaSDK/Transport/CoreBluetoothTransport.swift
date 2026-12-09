#if canImport(CoreBluetooth)
@preconcurrency import CoreBluetooth
import Foundation

/// One Bluetooth service a scale can offer, with the characteristics to use. See section 2.2.
struct ScaleService: Equatable, Sendable {
    /// The UUID of the service.
    let service: CBUUID

    /// The characteristic the scale notifies on.
    let notify: CBUUID

    /// The characteristic the application writes to. One service uses the same characteristic
    /// for both directions.
    let write: CBUUID

    /// The characteristics to discover, without duplicates.
    var characteristics: [CBUUID] {
        notify == write ? [notify] : [notify, write]
    }

    /// Creates a service from UUID strings.
    init(service: String, notify: String, write: String) {
        self.service = CBUUID(string: service)
        self.notify = CBUUID(string: notify)
        self.write = CBUUID(string: write)
    }
}

/// The Bluetooth identifiers and limits of the protocol. See section 2.
enum BluetoothProfile {
    /// The services of the protocol. A scale offers one of them.
    static let services = [
        ScaleService(service: "1820", notify: "2A80", write: "2A80"),
        ScaleService(
            service: "49535343-FE7D-4AE5-8FA9-9FAFD205E455",
            notify: "49535343-1E4D-4BD9-BA61-23C647249616",
            write: "49535343-8841-43F4-A8D4-ECBE34729BB3"
        ),
        ScaleService(
            service: "0000FE40-CC7A-482A-984A-7F2ED5B3E58F",
            notify: "0000FE42-8E22-4541-9D4C-21EDAE82ED19",
            write: "0000FE41-8E22-4541-9D4C-21EDAE82ED19"
        ),
    ]

    /// Finds the service to use among the services a device offers.
    ///
    /// - Parameter offered: The UUIDs of the services the device offers.
    /// - Returns: The first service of the protocol that the device offers, or `nil`.
    static func service(offeredIn offered: [CBUUID]) -> ScaleService? {
        services.first { offered.contains($0.service) }
    }

    /// The longest time to wait for a link to open.
    static let connectTimeout: DispatchTimeInterval = .seconds(10)

    /// The signal strength Core Bluetooth reports when it has no reading.
    static let unknownRSSI = 127
}

/// The transport that reaches scales over Bluetooth Low Energy.
///
/// All mutable state is used on `queue` only, which is also the queue Core Bluetooth calls back
/// on. That is what makes the type safe to share.
///
/// A running scan and an open link each keep the transport alive, so the central manager is not
/// released while they are in use.
final class CoreBluetoothTransport: NSObject, ScaleTransport, @unchecked Sendable {
    /// The serial queue for all Bluetooth work.
    private let queue = DispatchQueue(label: "\(SDKLog.subsystem).bluetooth")

    /// Decides from the advertised name whether a device is reported.
    private let accepts: @Sendable (String) -> Bool

    /// The central manager, created at the first use so that the permission prompt appears then.
    private var manager: CBCentralManager?

    /// The running scans.
    private var scans: [UUID: AsyncThrowingStream<TransportDiscovery, any Error>.Continuation] = [:]

    /// The devices the scans reported.
    private var discovered: [UUID: CBPeripheral] = [:]

    /// The links that are opening or open.
    private var links: [UUID: CoreBluetoothLink] = [:]

    /// The devices this transport asked to disconnect and has not yet heard back about. The
    /// callback for such a disconnect must not end a newer link to the same device.
    private var closing: Set<UUID> = []

    /// Creates the transport.
    ///
    /// - Parameter accepts: Returns `true` for the advertised names to report.
    init(accepts: @escaping @Sendable (String) -> Bool) {
        self.accepts = accepts
    }

    /// Scans for devices whose name is accepted. See `ScaleTransport.scan()`.
    func scan() -> AsyncThrowingStream<TransportDiscovery, any Error> {
        AsyncThrowingStream { continuation in
            let id = UUID()
            queue.async { self.beginScan(id, continuation) }
            // The strong reference keeps the transport alive until the scan ends.
            continuation.onTermination = { _ in
                self.queue.async { self.endScan(id) }
            }
        }
    }

    /// Opens a link to a device that a scan reported. See `ScaleTransport.connect(to:)`.
    func connect(to id: UUID) async throws -> any ScaleLink {
        try Task.checkCancellation()
        let attempt = UUID()
        let link = try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { continuation in
                queue.async { self.beginConnect(id, attempt, continuation) }
            }
        } onCancel: {
            queue.async { self.cancelConnect(id, attempt) }
        }
        guard !Task.isCancelled else {
            await link.close()
            throw CancellationError()
        }
        return link
    }

    // MARK: - Scanning (on `queue`)

    /// Returns the central manager, creating it at the first call.
    private func centralManager() -> CBCentralManager {
        if let manager {
            return manager
        }
        let created = CBCentralManager(delegate: self, queue: queue)
        manager = created
        return created
    }

    /// Registers a scan and starts scanning when Bluetooth is ready.
    private func beginScan(_ id: UUID, _ continuation: AsyncThrowingStream<TransportDiscovery, any Error>.Continuation) {
        scans[id] = continuation
        updateScanning(restart: true)
    }

    /// Removes a scan and stops scanning when it was the last one.
    private func endScan(_ id: UUID) {
        scans[id] = nil
        if scans.isEmpty, let manager, manager.state == .poweredOn {
            manager.stopScan()
            Log.bluetooth.info("scan stopped")
        }
    }

    /// Starts scanning when Bluetooth is on, and fails the scans when it cannot be used.
    ///
    /// - Parameter restart: Restart a running scan, so that a new scan stream also receives the
    ///   devices that were already reported.
    private func updateScanning(restart: Bool) {
        let manager = centralManager()
        if let error = Self.error(for: manager.state) {
            Log.bluetooth.error("cannot scan: \(error)")
            scans.values.forEach { $0.finish(throwing: error) }
            scans = [:]
            return
        }
        guard manager.state == .poweredOn, !scans.isEmpty, restart || !manager.isScanning else {
            return // Not ready yet: `centralManagerDidUpdateState` calls this again.
        }
        manager.stopScan()
        // Scales are recognised by name, so the scan cannot filter by service.
        manager.scanForPeripherals(withServices: nil)
        Log.bluetooth.info("scan started")
    }

    /// The error for a Bluetooth state in which nothing can be done, or `nil` for the others.
    private static func error(for state: CBManagerState) -> AcaiaError? {
        switch state {
        case .poweredOff: .bluetoothUnavailable(.poweredOff)
        case .unauthorized: .bluetoothUnavailable(.unauthorized)
        case .unsupported: .bluetoothUnavailable(.unsupported)
        case .poweredOn, .unknown, .resetting: nil
        @unknown default: nil
        }
    }

    // MARK: - Connecting (on `queue`)

    /// Starts opening a link and arms the timeout.
    private func beginConnect(_ id: UUID, _ attempt: UUID, _ continuation: CheckedContinuation<any ScaleLink, any Error>) {
        guard let manager, manager.state == .poweredOn else {
            continuation.resume(throwing: manager.flatMap { Self.error(for: $0.state) } ?? AcaiaError.scaleNotFound)
            return
        }
        guard let peripheral = discovered[id] else {
            continuation.resume(throwing: AcaiaError.scaleNotFound)
            return
        }
        guard links[id] == nil else {
            continuation.resume(throwing: AcaiaError.connectionFailed)
            return
        }
        // The strong reference keeps the transport alive for as long as the link is in `links`.
        let link = CoreBluetoothLink(peripheral: peripheral, attempt: attempt, queue: queue, opened: continuation) { error in
            self.endLink(id, error: error)
        }
        links[id] = link
        peripheral.delegate = link
        manager.connect(peripheral)
        Log.bluetooth.info("connecting to \(peripheral.identifier)")
        queue.asyncAfter(deadline: .now() + BluetoothProfile.connectTimeout) { [weak self, weak link] in
            guard let link, link.isOpening else {
                return
            }
            self?.endLink(id, error: AcaiaError.connectionTimedOut)
        }
    }

    /// Ends one connection attempt because its task was cancelled. Other attempts are left alone.
    private func cancelConnect(_ id: UUID, _ attempt: UUID) {
        guard links[id]?.attempt == attempt else {
            return
        }
        endLink(id, error: CancellationError())
    }

    /// Closes a link, for any reason, and forgets it.
    private func endLink(_ id: UUID, error: any Error) {
        guard let link = links.removeValue(forKey: id) else {
            return
        }
        Log.bluetooth.info("link to \(id) ended: \(error)")
        link.finish(error)
        guard let manager, manager.state == .poweredOn, link.peripheral.state != .disconnected else {
            return
        }
        closing.insert(id)
        manager.cancelPeripheralConnection(link.peripheral)
    }

    /// Handles the end of a connection that Core Bluetooth reports.
    private func connectionEnded(_ id: UUID, _ error: (any Error)?) {
        guard closing.remove(id) == nil else {
            return // This transport asked for it. A newer link to the same device is not affected.
        }
        Log.bluetooth.error("connection to \(id) ended: \(String(describing: error))")
        endLink(id, error: AcaiaError.connectionLost)
    }
}

extension CoreBluetoothTransport: CBCentralManagerDelegate {
    /// Reacts to Bluetooth being switched on or off.
    func centralManagerDidUpdateState(_ central: CBCentralManager) {
        Log.bluetooth.info("Bluetooth state changed to \(central.state.rawValue)")
        if central.state != .poweredOn {
            links.keys.forEach { endLink($0, error: AcaiaError.connectionLost) }
            discovered = [:]
            closing = []
        }
        updateScanning(restart: false)
    }

    /// Reports a device whose name is accepted to every running scan.
    func centralManager(
        _ central: CBCentralManager,
        didDiscover peripheral: CBPeripheral,
        advertisementData: [String: Any],
        rssi RSSI: NSNumber
    ) {
        // Some advertisements omit the name. The system then offers the name it last saw.
        let advertised = advertisementData[CBAdvertisementDataLocalNameKey] as? String
        guard let name = advertised ?? peripheral.name, accepts(name) else {
            return
        }
        discovered[peripheral.identifier] = peripheral
        let rssi = RSSI.intValue == BluetoothProfile.unknownRSSI ? nil : RSSI.intValue
        let discovery = TransportDiscovery(id: peripheral.identifier, name: name, rssi: rssi)
        scans.values.forEach { $0.yield(discovery) }
    }

    /// Continues opening the link once the connection is made.
    func centralManager(_ central: CBCentralManager, didConnect peripheral: CBPeripheral) {
        links[peripheral.identifier]?.didConnect()
    }

    /// Ends the link when the connection could not be made.
    func centralManager(_ central: CBCentralManager, didFailToConnect peripheral: CBPeripheral, error: (any Error)?) {
        connectionEnded(peripheral.identifier, error)
    }

    /// Ends the link when the connection dropped.
    func centralManager(
        _ central: CBCentralManager,
        didDisconnectPeripheral peripheral: CBPeripheral,
        error: (any Error)?
    ) {
        connectionEnded(peripheral.identifier, error)
    }
}
#endif
