// swift-tools-version:5.9
import PackageDescription

let package = Package(
    name: "Brisa",
    platforms: [.macOS(.v14)],
    dependencies: [
        // Atualizações. Versão exata, a mesma do Xcode: o `swift build` de publicar.sh não pega
        // sozinho uma versão mais nova no dia de publicar. Para subir, troque aqui e no Xcode.
        // Precisa ser 2.9 ou mais nova, por causa da assinatura da lista de versões (SURequireSignedFeed).
        .package(url: "https://github.com/sparkle-project/Sparkle", exact: "2.11.0")
    ],
    targets: [
        .executableTarget(
            name: "Brisa",
            dependencies: [.product(name: "Sparkle", package: "Sparkle")],
            path: "Sources/Brisa"
        )
    ]
)
