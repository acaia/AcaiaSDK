#if canImport(CoreBluetooth)
import CoreBluetooth
import Testing

@testable import AcaiaSDK

@Suite("BluetoothProfile")
struct BluetoothProfileTests {
    /// A service no scale offers.
    private let unknown = CBUUID(string: "180F")

    /// The protocol names three services, each with its own UUID.
    @Test("Three services are known")
    func threeServices() {
        #expect(BluetoothProfile.services.count == 3)
        #expect(Set(BluetoothProfile.services.map(\.service)).count == 3)
    }

    /// The service a scale offers selects the characteristics to use.
    @Test("The service is chosen by what the scale offers")
    func serviceIsChosenByOffer() {
        for service in BluetoothProfile.services {
            #expect(BluetoothProfile.service(offeredIn: [unknown, service.service]) == service)
        }
    }

    /// A device that offers none of the services cannot be used.
    @Test("A device without a known service has no match")
    func noKnownService() {
        #expect(BluetoothProfile.service(offeredIn: [unknown]) == nil)
        #expect(BluetoothProfile.service(offeredIn: []) == nil)
    }

    /// One service uses a single characteristic for both directions. The others use two.
    @Test("One service shares a characteristic for both directions")
    func sharedCharacteristic() {
        let shared = BluetoothProfile.services.filter { $0.notify == $0.write }
        #expect(shared.map(\.service) == [CBUUID(string: "1820")])
        #expect(shared.first?.characteristics == [CBUUID(string: "2A80")])
        #expect(BluetoothProfile.services.filter { $0.notify != $0.write }.allSatisfy { $0.characteristics.count == 2 })
    }
}
#endif
