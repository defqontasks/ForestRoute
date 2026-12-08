// swift-tools-version: 6.0

import PackageDescription

let package = Package(
    name: "ForestRoute",
    platforms: [.macOS(.v14)],
    products: [.executable(name: "ForestRoute", targets: ["ForestRoute"])],
    targets: [
        .executableTarget(
            name: "ForestRoute",
            path: "Sources",
            resources: [.process("Resources")]
        ),
        .testTarget(name: "CoreTests", dependencies: ["ForestRoute"], path: "Tests/CoreTests"),
    ]
)
