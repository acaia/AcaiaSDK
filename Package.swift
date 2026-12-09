// swift-tools-version: 6.0

// The manifest stays at the repository root so that Swift Package Manager can add the SDK by the
// repository's URL. The sources, the tests, and the example app are in `apple/`.

import PackageDescription

let package = Package(
    name: "AcaiaSDK",
    platforms: [
        .iOS(.v15),
        .macOS(.v12),
    ],
    products: [
        .library(name: "AcaiaSDK", targets: ["AcaiaSDK"]),
    ],
    targets: [
        .target(name: "AcaiaSDK", path: "apple/Sources/AcaiaSDK"),
        .testTarget(name: "AcaiaSDKTests", dependencies: ["AcaiaSDK"], path: "apple/Tests/AcaiaSDKTests"),
    ]
)
