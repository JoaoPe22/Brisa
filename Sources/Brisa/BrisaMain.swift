import AppKit

@main
enum BrisaMain {
    @MainActor
    static func main() {
        let app = NSApplication.shared
        let delegate = AppDelegate()
        app.delegate = delegate
        app.setActivationPolicy(.regular)
        // NSApplication guarda o delegate como referência fraca.
        withExtendedLifetime(delegate) {
            app.run()
        }
    }
}
