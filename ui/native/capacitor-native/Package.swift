// swift-tools-version: 5.9
import PackageDescription

let package = Package(
    name: "StoryforgeCapacitorNative",
    platforms: [.iOS(.v16)],
    products: [
        .library(
            name: "StoryforgeCapacitorNative",
            targets: ["StoryForgeNativePlugin"])
    ],
    dependencies: [
        .package(url: "https://github.com/ionic-team/capacitor.git", from: "9.0.0")
    ],
    targets: [
        .target(
            name: "StoryForgeNativePlugin",
            dependencies: [
                .product(name: "Capacitor", package: "capacitor")
            ],
            path: "ios/Sources/StoryForgeNativePlugin")
    ]
)
