import AppKit
import Combine
import SwiftUI

/// Janela rápida, como o Little Arc: uma página só, fora das listas de abas.
/// Fechar a descarta; ⌘O a leva para o perfil, sem recarregar.
@MainActor
final class LittleWindow: NSObject, ObservableObject, NSWindowDelegate {
    let tab: Tab
    /// Perfil de onde vêm os logins e para onde vai o histórico.
    let spaceID: UUID
    let window: NSWindow
    @Published var isEditing: Bool
    @Published var isFinding = false
    /// A página fechada pode voltar com ⇧⌘T?
    var isRemembered = true

    private unowned let store: BrowserStore
    private var titleObserver: AnyCancellable?
    private static let frameName = "BrisaRapida"

    init(tab: Tab, spaceID: UUID, store: BrowserStore) {
        self.tab = tab
        self.spaceID = spaceID
        self.store = store
        isEditing = tab.url == nil && tab.webView == nil
        window = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 900, height: 680),
            styleMask: [.titled, .closable, .miniaturizable, .resizable, .fullSizeContentView],
            backing: .buffered,
            defer: false
        )
        super.init()
        window.titleVisibility = .hidden
        window.titlebarAppearsTransparent = true
        window.titlebarSeparatorStyle = .none
        window.toolbar = NSToolbar()
        window.toolbarStyle = .unifiedCompact
        window.isReleasedWhenClosed = false
        window.tabbingMode = .disallowed
        window.minSize = NSSize(width: 480, height: 320)
        window.delegate = self
        window.contentView = NSHostingView(fillingTitleBar: LittleView(little: self)
            .environmentObject(store)
            .environmentObject(store.prefs))
        titleObserver = tab.$title.sink { [weak self] in self?.window.title = $0 }

        if !window.setFrameUsingName(Self.frameName) { window.center() }
        // Com outra janela rápida aberta, abre um pouco abaixo dela em vez de cobri-la.
        if let last = store.littleWindows.last?.window {
            window.setFrameTopLeftPoint(NSPoint(x: last.frame.minX + 24, y: last.frame.maxY - 24))
        }
    }

    func submit(_ input: String) {
        isEditing = false
        if let url = AddressParser.url(from: input) { store.load(url, in: tab) }
        focusPage()
    }

    func choose(_ suggestion: Suggestion) {
        switch suggestion {
        case .history(let entry):
            submit(entry.url)
        case .tab(let other):
            store.select(other)
            other.owner?.showWindow()
            window.close()
        }
    }

    /// Esc sem página nenhuma fecha a janela: não sobra nada para mostrar.
    func cancelEditing() {
        isEditing = false
        if tab.webView == nil { window.close() } else { focusPage() }
    }

    func focusPage() {
        if let webView = tab.webView { window.makeFirstResponder(webView) }
    }

    func windowWillClose(_ notification: Notification) {
        window.saveFrame(usingName: Self.frameName)
        window.contentView = nil
        store.littleWindowDidClose(self)
    }

    func window(_ window: NSWindow,
                willUseFullScreenPresentationOptions proposed: NSApplication.PresentationOptions)
        -> NSApplication.PresentationOptions { .pageFullScreen }
}

@MainActor
private struct LittleView: View {
    @EnvironmentObject private var store: BrowserStore
    @EnvironmentObject private var prefs: Preferences
    @ObservedObject var little: LittleWindow

    var body: some View {
        let space = store.space(of: little.tab)
        ZStack {
            WindowBackground(space: space, isTinted: prefs.tintWindow)
            VStack(spacing: 0) {
                GlassGroup {
                    HStack(spacing: 8) {
                        NavigationBar(tab: little.tab) { little.isEditing = true }
                        if let space { moveMenu(space) }
                    }
                }
                .padding(.leading, Metrics.windowButtonsWidth)
                .padding(.trailing, 8)
                .frame(height: 40)
                PageContent(tab: little.tab, takesFocus: !little.isEditing)
                    .background(Color(nsColor: .windowBackgroundColor))
                    .overlay(alignment: .top) { ProgressLine(tab: little.tab, color: space?.color.color) }
                    .overlay(alignment: .topTrailing) {
                        if little.isFinding {
                            FindBar(tab: little.tab) {
                                little.isFinding = false
                                little.focusPage()
                            }
                        }
                    }
            }
            if little.isEditing {
                CommandBar(initialText: little.tab.url?.absoluteString ?? "", mode: .editAddress, owner: little.tab,
                           onSubmit: { little.submit($0) }, onChoose: { little.choose($0) },
                           onCancel: { little.cancelEditing() })
            }
        }
        .ignoresSafeArea()
    }

    /// O clique leva ao perfil da janela; a seta mostra os outros.
    private func moveMenu(_ space: Space) -> some View {
        Menu("Abrir em \(space.name)") {
            ForEach(store.spaces.filter { $0.isPrivate == space.isPrivate }) { target in
                Button(target.name) { store.move(little, to: target.id) }
            }
        } primaryAction: {
            store.move(little, to: space.id)
        }
        .menuStyle(.button)
        .glassButton()
        .fixedSize()
        .disabled(little.tab.url == nil)
        .help("Abrir como aba (⌘O)")
    }
}

extension NSApplication.PresentationOptions {
    /// Em tela cheia, a barra nativa vazia se esconde junto com o menu em vez de cobrir a página.
    static let pageFullScreen: Self = [.fullScreen, .autoHideMenuBar, .autoHideDock, .autoHideToolbar]
}

extension NSHostingView {
    /// Sem área reservada para a barra nativa: com ela, o SwiftUI não entrega os cliques
    /// às abas do topo nem à página quando passam por baixo dos botões da janela.
    convenience init(fillingTitleBar view: Content) {
        self.init(rootView: view)
        safeAreaRegions = []
    }
}
