import SwiftUI

/// An example app for the Acaia SDK: it finds a scale, connects to it, and shows the weight,
/// the timer, and the battery level.
@main
struct AcaiaExampleApp: App {
    var body: some Scene {
        WindowGroup {
            ScanView()
        }
    }
}
