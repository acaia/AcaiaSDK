import XCTest

/// Walks through the example app with the simulated scale, one step at a time, the way a user
/// would: scan, stop, connect, open, go back, and disconnect.
@MainActor
final class ExampleFlowTests: XCTestCase {
    /// The longest time to wait for the app to react.
    private static let timeout: TimeInterval = 10

    /// The name of the simulated scale.
    private static let scaleName = "ACAIAM-O SIMULATED"

    /// The app under test.
    private let app = XCUIApplication()

    /// Finds a button by the start of its label. A button that shows a progress indicator has a
    /// longer label than its title.
    private func button(_ title: String) -> XCUIElement {
        app.buttons.matching(NSPredicate(format: "label BEGINSWITH %@", title)).firstMatch
    }

    /// Finds any element by its label.
    private func element(_ label: String) -> XCUIElement {
        app.descendants(matching: .any).matching(NSPredicate(format: "label == %@", label)).firstMatch
    }

    /// Returns from the scale screen to the scan screen with the back button. The button is found
    /// by its identifier, because its place among the navigation bar's buttons differs between iOS
    /// versions.
    private func goBack() {
        app.buttons["BackButton"].firstMatch.tap()
    }

    /// Waits until an element is enabled.
    private func waitUntilEnabled(_ element: XCUIElement) -> Bool {
        let enabled = XCTNSPredicateExpectation(predicate: NSPredicate(format: "isEnabled == true"), object: element)
        return XCTWaiter().wait(for: [enabled], timeout: Self.timeout) == .completed
    }

    /// Scanning starts and stops only when the user asks, and the results stay after a stop.
    func testScanStartsAndStopsOnRequest() {
        app.launch()
        XCTAssertTrue(element("Press Scan to look for scales.").waitForExistence(timeout: Self.timeout))
        XCTAssertFalse(element(Self.scaleName).exists, "nothing is found before the user scans")

        button("Scan").tap()
        XCTAssertTrue(button("Stop").waitForExistence(timeout: Self.timeout), "Scan turns into Stop")
        XCTAssertTrue(element(Self.scaleName).waitForExistence(timeout: Self.timeout))
        XCTAssertTrue(element("Not connected").exists)

        button("Stop").tap()
        XCTAssertTrue(button("Scan").waitForExistence(timeout: Self.timeout), "Stop turns back into Scan")
        XCTAssertTrue(element(Self.scaleName).exists, "the results stay after the scan stops")
    }

    /// A scale stays connected when its screen closes, and the list shows the connection state.
    func testConnectionSurvivesLeavingTheScaleScreen() {
        app.launch()
        button("Scan").tap()
        XCTAssertTrue(button("Connect").waitForExistence(timeout: Self.timeout))
        button("Stop").tap()

        button("Connect").tap()
        XCTAssertTrue(element("Connected").waitForExistence(timeout: Self.timeout))
        XCTAssertFalse(button("Tare").exists, "connecting does not open the scale screen")

        button("Open").tap()
        XCTAssertTrue(button("Tare").waitForExistence(timeout: Self.timeout))
        XCTAssertTrue(element("Raw data").exists)
        XCTAssertTrue(element("Status: battery 87 %").waitForExistence(timeout: Self.timeout), "the scale sent its status")
        button("Read status").tap()
        let timerChoice = app.buttons.matching(NSPredicate(format: "label == %@", "0.2 s")).element(boundBy: 1)
        XCTAssertTrue(timerChoice.isSelected, "the app connected with a timer interval of 0.2 s")
        button("0.5 s").tap()
        XCTAssertTrue(button("0.5 s").isSelected, "the weight interval was set")
        XCTAssertTrue(timerChoice.isSelected, "the timer interval stays as it was")
        XCTAssertFalse(element("The scale is not connected.").exists)
        button("Start").tap()
        XCTAssertTrue(waitUntilEnabled(button("Reset")) || waitUntilEnabled(button("Stop")), "the timer started")

        goBack()
        XCTAssertTrue(button("Open").waitForExistence(timeout: Self.timeout))
        XCTAssertTrue(element("Connected").exists, "going back does not disconnect")

        button("Open").tap()
        XCTAssertTrue(button("Tare").waitForExistence(timeout: Self.timeout), "the scale can be opened again")
        XCTAssertTrue(waitUntilEnabled(button("Stop")), "the timer kept running while the screen was closed")
        goBack()

        XCTAssertTrue(button("Disconnect").waitForExistence(timeout: Self.timeout))
        button("Disconnect").tap()
        XCTAssertTrue(element("Not connected").waitForExistence(timeout: Self.timeout))
        XCTAssertTrue(button("Connect").exists)
    }

    /// The Disconnect button on the scale screen disconnects and returns to the list.
    func testDisconnectFromTheScaleScreen() {
        app.launch()
        button("Scan").tap()
        XCTAssertTrue(button("Connect").waitForExistence(timeout: Self.timeout))
        button("Connect").tap()
        XCTAssertTrue(button("Open").waitForExistence(timeout: Self.timeout))
        button("Open").tap()
        XCTAssertTrue(button("Tare").waitForExistence(timeout: Self.timeout))

        app.navigationBars.buttons["Disconnect"].tap()
        XCTAssertTrue(element("Not connected").waitForExistence(timeout: Self.timeout))
        XCTAssertFalse(button("Tare").exists)
    }
}
