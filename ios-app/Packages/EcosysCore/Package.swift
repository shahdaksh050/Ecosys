// swift-tools-version: 6.0
import PackageDescription

let package = Package(
    name: "EcosysCore",
    platforms: [
        .iOS(.v18),
        .macOS(.v14)
    ],
    products: [
        .library(
            name: "EcosysCore",
            targets: ["EcosysCore"]
        )
    ],
    targets: [
        .target(
            name: "EcosysCore"
        ),
        .testTarget(
            name: "EcosysCoreTests",
            dependencies: ["EcosysCore"]
        )
    ]
)
