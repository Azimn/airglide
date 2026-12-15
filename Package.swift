// swift-tools-version: 5.10
import PackageDescription

let package = Package(
    name: "Airglide",
    platforms: [.macOS(.v14)],
    targets: [
        .executableTarget(name: "Airglide"),
        .testTarget(name: "AirglideTests", dependencies: ["Airglide"])
    ]
)
