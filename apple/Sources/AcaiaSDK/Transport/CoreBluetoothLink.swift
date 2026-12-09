#if canImport(CoreBluetooth)
@preconcurrency import CoreBluetooth
import Foundation

/// A link to one scale over Bluetooth Low Energy.
///
/// The link is the delegate of its peripheral. After the connection is made it finds which
/// service of the protocol the scale offers, discovers the characteristics of that service, and
/// turns notifications on. Only then does it count as open.
///
/// All mutable state is used on `queue` only, which is the queue Core Bluetooth calls back on.
final class CoreBluetoothLink: NSObject, ScaleLink, @unchecked Sendable {
    /// The most writes that can wait for the peripheral to accept them.
    private static let maxPendingWrites = 32

    /// The bytes the scale sends. See `ScaleLink.incoming`.
    let incoming: AsyncStream<[UInt8]>

    /// The peripheral this link talks to.
    let peripheral: CBPeripheral

    /// Identifies the connection attempt that created this link.
    let attempt: UUID

    /// Feeds `incoming`.
    private let continuation: AsyncStream<[UInt8]>.Continuation

    /// The serial queue of the transport.
    private let queue: DispatchQueue

    /// Asks the transport to close this link. Call on `queue`.
    private let end: (any Error) -> Void

    /// Resumed when the link opens or fails to open. `nil` afterwards.
    private var opened: CheckedContinuation<any ScaleLink, any Error>?

    /// The service of the protocol that the scale offers. `nil` until it is found.
    private var service: ScaleService?

    /// The characteristic to write commands to. `nil` until the link is open and after it closes.
    private var writeCharacteristic: CBCharacteristic?

    /// The writes the peripheral has not accepted yet, oldest first.
    private var pendingWrites: [Data] = []

    /// Whether the link is still being opened.
    var isOpening: Bool {
        opened != nil
    }

    /// Creates a link that is not connected yet.
    ///
    /// - Parameters:
    ///   - peripheral: The peripheral to talk to.
    ///   - attempt: Identifies the connection attempt.
    ///   - queue: The serial queue of the transport.
    ///   - opened: Resumed with this link when it is open, or with an error.
    ///   - end: Asks the transport to close this link.
    init(
        peripheral: CBPeripheral,
        attempt: UUID,
        queue: DispatchQueue,
        opened: CheckedContinuation<any ScaleLink, any Error>,
        end: @escaping (any Error) -> Void
    ) {
        self.peripheral = peripheral
        self.attempt = attempt
        self.queue = queue
        self.opened = opened
        self.end = end
        (incoming, continuation) = AsyncStream.makeStream(of: [UInt8].self)
    }

    /// Queues one command frame for the scale. See `ScaleLink.write(_:)`.
    func write(_ bytes: [UInt8]) async throws {
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, any Error>) in
            queue.async {
                continuation.resume(with: Result { try self.enqueue(bytes) })
            }
        }
    }

    /// Closes the link. See `ScaleLink.close()`.
    func close() async {
        await withCheckedContinuation { (continuation: CheckedContinuation<Void, Never>) in
            queue.async {
                self.end(AcaiaError.notConnected)
                continuation.resume()
            }
        }
    }

    // MARK: - On `queue`

    /// Starts service discovery. Called by the transport when the connection is made.
    func didConnect() {
        peripheral.discoverServices(BluetoothProfile.services.map(\.service))
    }

    /// Marks the link as closed. Called by the transport, which also drops the connection.
    ///
    /// - Parameter error: The reason, reported to the caller that is waiting for the link to open.
    func finish(_ error: any Error) {
        opened?.resume(throwing: error)
        opened = nil
        writeCharacteristic = nil
        pendingWrites = []
        continuation.finish()
    }

    /// Adds one command frame to the pending writes and sends what the peripheral accepts.
    private func enqueue(_ bytes: [UInt8]) throws {
        guard writeCharacteristic != nil, peripheral.state == .connected else {
            throw AcaiaError.notConnected
        }
        guard pendingWrites.count < Self.maxPendingWrites else {
            Log.bluetooth.error("\(peripheral.identifier) does not accept writes")
            throw AcaiaError.connectionLost
        }
        pendingWrites.append(Data(bytes))
        flushWrites()
    }

    /// Sends pending writes for as long as the peripheral accepts them.
    ///
    /// The protocol uses Write Without Response, which Core Bluetooth drops when its buffer is
    /// full, so each write waits until the peripheral is ready. A device that does not offer
    /// Write Without Response is written to with a response instead.
    private func flushWrites() {
        guard let characteristic = writeCharacteristic else {
            return
        }
        let withoutResponse = characteristic.properties.contains(.writeWithoutResponse)
        while let next = pendingWrites.first, !withoutResponse || peripheral.canSendWriteWithoutResponse {
            peripheral.writeValue(next, for: characteristic, type: withoutResponse ? .withoutResponse : .withResponse)
            pendingWrites.removeFirst()
        }
    }

    /// Reports a failure while opening and asks the transport to close the link.
    private func fail(_ error: AcaiaError, _ underlying: (any Error)?) {
        Log.bluetooth.error("opening the link to \(peripheral.identifier) failed: \(String(describing: underlying))")
        end(error)
    }
}

extension CoreBluetoothLink: CBPeripheralDelegate {
    /// Continues with the characteristics of the service the scale offers.
    func peripheral(_ peripheral: CBPeripheral, didDiscoverServices error: (any Error)?) {
        let offered = peripheral.services ?? []
        guard
            let match = BluetoothProfile.service(offeredIn: offered.map(\.uuid)),
            let found = offered.first(where: { $0.uuid == match.service })
        else {
            fail(error == nil ? .serviceNotFound : .connectionFailed, error)
            return
        }
        Log.bluetooth.info("\(peripheral.identifier) offers service \(match.service.uuidString)")
        service = match
        peripheral.discoverCharacteristics(match.characteristics, for: found)
    }

    /// Turns notifications on once the characteristics are found. One service uses the same
    /// characteristic for notifications and for writes.
    func peripheral(
        _ peripheral: CBPeripheral,
        didDiscoverCharacteristicsFor service: CBService,
        error: (any Error)?
    ) {
        let characteristics = service.characteristics ?? []
        guard
            let match = self.service,
            let notify = characteristics.first(where: { $0.uuid == match.notify }),
            let write = characteristics.first(where: { $0.uuid == match.write })
        else {
            fail(error == nil ? .serviceNotFound : .connectionFailed, error)
            return
        }
        writeCharacteristic = write
        peripheral.setNotifyValue(true, for: notify)
    }

    /// Reports the link as open once notifications are on.
    func peripheral(
        _ peripheral: CBPeripheral,
        didUpdateNotificationStateFor characteristic: CBCharacteristic,
        error: (any Error)?
    ) {
        guard error == nil, characteristic.isNotifying else {
            fail(.connectionFailed, error)
            return
        }
        Log.bluetooth.info("link to \(peripheral.identifier) is open")
        opened?.resume(returning: self)
        opened = nil
    }

    /// Passes on the bytes of one notification.
    func peripheral(
        _ peripheral: CBPeripheral,
        didUpdateValueFor characteristic: CBCharacteristic,
        error: (any Error)?
    ) {
        if let error {
            Log.bluetooth.error("notification from \(peripheral.identifier) failed: \(error)")
            return
        }
        guard characteristic.uuid == service?.notify, let value = characteristic.value else {
            return
        }
        continuation.yield([UInt8](value))
    }

    /// Sends the writes that were waiting for the peripheral.
    func peripheralIsReady(toSendWriteWithoutResponse peripheral: CBPeripheral) {
        flushWrites()
    }

    /// Records a write that the peripheral rejected. Only writes with a response report back.
    func peripheral(_ peripheral: CBPeripheral, didWriteValueFor characteristic: CBCharacteristic, error: (any Error)?) {
        if let error {
            Log.bluetooth.error("write to \(peripheral.identifier) failed: \(error)")
        }
    }
}
#endif
