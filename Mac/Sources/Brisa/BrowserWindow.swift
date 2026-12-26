import AppKit
import Combine
import SwiftUI

/// Uma janela com abas. A primeira é a principal: fechada, ela só se esconde, e as abas continuam nela.
/// As outras nascem de uma aba arrastada para fora, e as abas delas fecham junto.
@MainActor
final class BrowserWindow: NSObject, NSWindowDelegate {
    let store: BrowserStore
    let window: NSWindow
    private var titleBarStyle: AnyCancellable?
    /// Esta janela acabou.
    private let onClose: (BrowserWindow) -> Void

    init(store: BrowserStore, onClose: @escaping (BrowserWindow) -> Void) {
        self.store = store
        self.onClose = onClose
        window = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 1280, height: 820),
            styleMask: [.titled, .closable, .miniaturizable, .resizable, .fullSizeContentView],
            backing: .buffered,
            defer: false
        )
        super.init()
        store.window = window
        window.title = "Brisa"
        window.titleVisibility = .hidden
        window.titlebarAppearsTransparent = true
        window.isReleasedWhenClosed = false
        window.tabbingMode = .disallowed
        // A barra vazia só existe para o macOS centralizar os botões da janela na altura da nossa.
        window.toolbar = NSToolbar()
        window.titlebarSeparatorStyle = .none
        titleBarStyle = store.prefs.$floatingPage.sink { [weak self] isFloating in
            self?.window.toolbarStyle = isFloating ? .unified : .unifiedCompact
        }
        window.delegate = self
        window.minSize = NSSize(width: 640, height: 420)
        window.contentView = NSHostingView(fillingTitleBar: RootView()
            .environmentObject(store)
            .environmentObject(store.prefs))
        // O lugar das outras janelas é escolhido por quem as abre.
        guard store.isMain else { return }
        if !window.setFrameUsingName("BrisaMain") { window.center() }
        window.setFrameAutosaveName("BrisaMain")
    }

    /// Em tela cheia ou com zoom: a janela não deixa nada de fora ao alcance do mouse.
    var fillsScreen: Bool { window.styleMask.contains(.fullScreen) || window.isZoomed }

    /// O ponto está na página, e não nas abas?
    func isOverPage(_ point: NSPoint) -> Bool {
        guard window.frame.contains(point) else { return false }
        let inside = window.convertPoint(fromScreen: point)
        if store.prefs.tabLayout == .sidebar { return inside.x > Metrics.sidebarWidth }
        return inside.y < window.frame.height - store.prefs.titleBarHeight
    }

    /// Lugar para uma janela do tamanho desta, com o alto dela embaixo do mouse e inteira na tela dele.
    func place(at point: NSPoint) -> NSRect {
        let screen = NSScreen.screens.first { NSMouseInRect(point, $0.frame, false) } ?? window.screen
        let area = screen?.visibleFrame ?? window.frame
        let wanted = fillsScreen ? NSSize(width: 1280, height: 820) : window.frame.size
        let size = NSSize(width: min(wanted.width, area.width), height: min(wanted.height, area.height))
        let left = min(max(point.x - 120, area.minX), area.maxX - size.width)
        let bottom = min(max(point.y + 20 - size.height, area.minY), area.maxY - size.height)
        return NSRect(origin: NSPoint(x: left, y: bottom), size: size)
    }

    // MARK: NSWindowDelegate

    /// Os menus, os links de outros apps e as extensões valem para a janela usada por último.
    func windowDidBecomeKey(_ notification: Notification) { store.shared.lastUsed = store }

    func windowWillClose(_ notification: Notification) {
        guard !store.isMain else { return }
        window.contentView = nil
        store.leave()
        onClose(self)
    }

    func window(_ window: NSWindow,
                willUseFullScreenPresentationOptions proposed: NSApplication.PresentationOptions)
        -> NSApplication.PresentationOptions { .pageFullScreen }
}
