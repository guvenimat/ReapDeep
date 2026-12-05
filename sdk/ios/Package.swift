// swift-tools-version: 5.9
import PackageDescription

let package = Package(
    name: "ReapDeep",
    platforms: [.iOS(.v15), .macOS(.v12)],
    products: [
        .library(name: "ReapDeep", targets: ["ReapDeep"]),
        .executable(name: "ReapDeepSample", targets: ["ReapDeepSample"]),
    ],
    targets: [
        .target(name: "ReapDeep"),
        .executableTarget(name: "ReapDeepSample", dependencies: ["ReapDeep"]),
        .testTarget(name: "ReapDeepTests", dependencies: ["ReapDeep"]),
    ],
    swiftLanguageVersions: [.v5]
)
