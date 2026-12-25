// swift-tools-version:5.7
import PackageDescription

let package = Package(
    name: "QingJing",
    platforms: [.macOS(.v13)],
    products: [
        .library(name: "QingJingCore", targets: ["QingJingCore"]),
        .executable(name: "QingJing", targets: ["QingJingApp"])
    ],
    targets: [
        .target(name: "QingJingCore", path: "Sources/QingJingCore"),
        .executableTarget(name: "QingJingApp", dependencies: ["QingJingCore"], path: "Sources/QingJingApp"),
        .testTarget(name: "QingJingCoreTests", dependencies: ["QingJingCore"], path: "Tests/QingJingCoreTests")
    ]
)