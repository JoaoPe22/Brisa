import AppKit
import SwiftUI
import WebKit

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate, NSMenuItemValidation {
    /// O da janela principal, que existe desde antes dela.
    private let mainStore = BrowserStore()
    /// A primeira é a principal.
    private var windows: [BrowserWindow] = []
    /// Criado cedo, como o Sparkle pede, para já procurar versões ao abrir.
    private let updater = Updater()
    private var settingsWindow: NSWindow?
    private let settingsRouter = SettingsRouter()
    private var swipeMonitor: Any?
    private var controlMonitor: Any?
    private var paneMonitor: Any?
    private var swipeDistance: CGFloat = 0
    private var swipeHandled = false

    /// A janela usada por último: os menus valem para ela.
    private var store: BrowserStore { mainStore.active }
    private var window: NSWindow? { store.window }

    private func browserWindow(_ window: NSWindow?) -> BrowserWindow? {
        windows.first { $0.window === window }
    }

    // MARK: Ciclo de vida

    func applicationDidFinishLaunching(_ notification: Notification) {
        NSApp.mainMenu = makeMenu()
        store.prefs.applyTheme()
        mainStore.shared.openSettings = { [weak self] pane in self?.showSettings(pane) }
        TabDrag.shared.onDropOutside = { [weak self] tab, point in self?.dropOutside(tab, at: point) }

        open(mainStore).window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)

        swipeMonitor = NSEvent.addLocalMonitorForEvents(matching: .scrollWheel) { [weak self] event in
            self?.handleSwipe(event)
            return event
        }
        controlMonitor = NSEvent.addLocalMonitorForEvents(matching: [.flagsChanged, .keyDown]) { [weak self] event in
            guard let self else { return event }
            if event.type == .flagsChanged {
                if !event.modifierFlags.contains(.control) { commitSwitchers() }
                return event
            }
            // ⌃Tab: a página e o foco dos campos pegariam a tecla antes do menu.
            let modifiers = event.modifierFlags.intersection([.command, .option, .control])
            guard event.keyCode == 48, modifiers == .control else { return event }
            stepSwitcher(by: event.modifierFlags.contains(.shift) ? -1 : 1)
            return nil
        }
        paneMonitor = NSEvent.addLocalMonitorForEvents(matching: .leftMouseDown) { [weak self] event in
            // Tela dividida: o clique em uma das páginas leva o teclado para ela.
            if let self, let store = browserWindow(event.window)?.store, store.splitPartner != nil {
                var view = event.window?.contentView?.hitTest(event.locationInWindow)
                while let current = view, !(current is WKWebView) { view = current.superview }
                if let webView = view as? WKWebView { store.focusPane(webView) }
            }
            return event
        }
        mainStore.start()
        // O Brisa foi aberto por um link: a janela rápida dele fica na frente.
        store.littleWindows.last?.window.makeKeyAndOrderFront(nil)
    }

    func applicationDidResignActive(_ notification: Notification) { commitSwitchers() }

    private func commitSwitchers() { windows.forEach { $0.store.commitSwitcher() } }

    // MARK: Várias janelas

    private func open(_ store: BrowserStore) -> BrowserWindow {
        let opened = BrowserWindow(store: store) { [weak self] closed in
            self?.windows.removeAll { $0 === closed }
        }
        windows.append(opened)
        return opened
    }

    /// A aba arrastada não caiu em nenhuma lista. Fora do Brisa, ela vai, com a página como está, para uma
    /// janela nova embaixo do mouse. Em tela cheia ou com zoom, vale também soltar sobre a página.
    private func dropOutside(_ tab: Tab, at point: NSPoint) {
        guard let origin = windows.first(where: { $0.store === tab.owner }),
              origin.store.allTabs.contains(where: { $0 === tab }) else { return } // Fechou durante o arrasto.
        if let under = TabDrag.brisaWindow(at: point),
           !(under === origin.window && origin.fillsScreen && origin.isOverPage(point)) { return }
        let place = origin.place(at: point)
        // Sozinha, a aba já tem uma janela só dela: é a janela que vai para lá.
        if origin.store.isAlone(tab) {
            if !origin.fillsScreen { origin.window.setFrame(place, display: true) }
            return
        }
        let opened = open(BrowserStore(sharing: origin.store))
        opened.window.setFrame(place, display: false)
        opened.store.start(with: tab)
        opened.window.makeKeyAndOrderFront(nil)
    }

    /// Dois dedos na horizontal, sobre a barra lateral, trocam de perfil.
    private func handleSwipe(_ event: NSEvent) {
        guard let store = browserWindow(event.window)?.store, event.hasPreciseScrollingDeltas, event.momentumPhase == [],
              store.prefs.tabLayout == .sidebar, store.tabsVisible,
              event.locationInWindow.x < Metrics.sidebarWidth else { return }
        if event.phase == .began {
            swipeDistance = 0
            swipeHandled = false
        }
        guard !swipeHandled, abs(event.scrollingDeltaX) > abs(event.scrollingDeltaY) else { return }
        swipeDistance += event.scrollingDeltaX
        if abs(swipeDistance) > 60 {
            swipeHandled = true
            store.cycleSpace(by: swipeDistance < 0 ? 1 : -1)
        }
    }

    // MARK: Ajustes

    private func showSettings(_ pane: SettingsPane? = nil) {
        if let pane { settingsRouter.pane = pane }
        if settingsWindow == nil {
            let actions = SettingsActions(
                importLinks: { [weak self] in self?.importLinks() },
                exportTabs: { [weak self] in self?.exportTabs() },
                clearData: { [weak self] in
                    if let self { clearData(in: mainStore) }
                }
            )
            let view = SettingsView(router: settingsRouter, actions: actions)
                // O da principal: as outras janelas podem fechar antes dos Ajustes.
                .environmentObject(mainStore)
                .environmentObject(store.prefs)
                .environmentObject(updater)
            let newWindow = NSWindow(
                contentRect: NSRect(x: 0, y: 0, width: 780, height: 560),
                styleMask: [.titled, .closable, .resizable, .fullSizeContentView],
                backing: .buffered,
                defer: false
            )
            newWindow.title = "Ajustes do Brisa"
            newWindow.toolbar = NSToolbar()
            newWindow.isReleasedWhenClosed = false
            newWindow.tabbingMode = .disallowed
            newWindow.contentView = NSHostingView(rootView: view)
            newWindow.center()
            settingsWindow = newWindow
        }
        settingsWindow?.makeKeyAndOrderFront(nil)
    }

    @objc private func openSettings() { showSettings() }
    @objc private func checkForUpdates() { updater.check() }

    @objc private func exportTabs() {
        let panel = NSSavePanel()
        panel.nameFieldStringValue = "Abas do Brisa.md"
        guard panel.runModal() == .OK, let file = panel.url else { return }
        do {
            try store.exportMarkdown().write(to: file, atomically: true, encoding: .utf8)
        } catch {
            Dialogs.show("Não foi possível exportar", error.localizedDescription)
        }
    }

    func application(_ application: NSApplication, open urls: [URL]) {
        if store.prefs.linksInLittleWindow {
            for url in urls { store.openLittleWindow(url) }
            return
        }
        for url in urls { store.newTab(url) }
        store.commandMode = nil
        window?.makeKeyAndOrderFront(nil)
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows: Bool) -> Bool {
        // hasVisibleWindows também conta a janela rápida e os Ajustes.
        // Escondida, a principal volta com as abas dela; sem nenhuma, basta a outra janela aberta.
        if let window = mainStore.window, !window.isVisible, !window.isMiniaturized, !mainStore.isEmpty {
            window.makeKeyAndOrderFront(nil)
        }
        return true
    }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        if store.downloads.hasRunning,
           !Dialogs.confirm("Há downloads em andamento", "Se você sair agora, eles serão cancelados.", button: "Sair") {
            return .terminateCancel
        }
        return .terminateNow
    }

    func applicationWillTerminate(_ notification: Notification) {
        store.saveSession()
        store.saveHistory()
    }

    // MARK: Menus

    /// Segue os atalhos do Arc 1.177. Ficam de fora os de recursos que o Brisa não tem.
    func makeMenu() -> NSMenu {
        let main = NSMenu()

        func add(_ title: String, _ items: [NSMenuItem]) {
            let menu = NSMenu(title: title)
            items.forEach { menu.addItem($0) }
            let holder = NSMenuItem(title: title, action: nil, keyEquivalent: "")
            holder.submenu = menu
            main.addItem(holder)
        }

        /// Item tratado por este delegate.
        func own(_ title: String, _ action: Selector, _ key: String = "",
                 _ modifiers: NSEvent.ModifierFlags = .command, tag: Int = 0) -> NSMenuItem {
            let item = NSMenuItem(title: title, action: action, keyEquivalent: key)
            item.keyEquivalentModifierMask = modifiers
            item.target = self
            item.tag = tag
            return item
        }

        /// Item tratado por quem estiver com o foco (campo de texto, página, janela).
        func system(_ title: String, _ action: Selector, _ key: String = "",
                    _ modifiers: NSEvent.ModifierFlags = .command) -> NSMenuItem {
            let item = NSMenuItem(title: title, action: action, keyEquivalent: key)
            item.keyEquivalentModifierMask = modifiers
            return item
        }

        /// Segundo atalho para a mesma ação, sem aparecer no menu.
        func alias(_ action: Selector, _ key: String, _ modifiers: NSEvent.ModifierFlags = .command,
                   tag: Int = 0) -> NSMenuItem {
            let item = own("", action, key, modifiers, tag: tag)
            item.isHidden = true
            item.allowsKeyEquivalentWhenHidden = true
            return item
        }

        let up = String(Character(UnicodeScalar(UInt32(NSUpArrowFunctionKey))!))
        let down = String(Character(UnicodeScalar(UInt32(NSDownArrowFunctionKey))!))
        let left = String(Character(UnicodeScalar(UInt32(NSLeftArrowFunctionKey))!))
        let right = String(Character(UnicodeScalar(UInt32(NSRightArrowFunctionKey))!))

        let updates = own("Procurar atualizações…", #selector(checkForUpdates))
        updates.isHidden = !updater.isAvailable

        add("Brisa", [
            system("Sobre o Brisa", #selector(NSApplication.orderFrontStandardAboutPanel(_:))),
            updates,
            .separator(),
            own("Ajustes…", #selector(openSettings), ","),
            own("Limpar dados de navegação…", #selector(clearData)),
            .separator(),
            system("Ocultar o Brisa", #selector(NSApplication.hide(_:)), "h"),
            system("Ocultar outros", #selector(NSApplication.hideOtherApplications(_:)), "h", [.command, .option]),
            .separator(),
            system("Sair do Brisa", #selector(NSApplication.terminate(_:)), "q")
        ])

        add("Arquivo", [
            own("Nova aba", #selector(newTab), "t"),
            // Janela nova só se abre arrastando uma aba para fora: ⌘N traz a janela de volta, pronta para digitar.
            alias(#selector(newTab), "n"),
            own("Nova janela rápida", #selector(newLittleWindow), "n", [.command, .option]),
            own("Levar página para o perfil", #selector(moveLittleToSpace), "o"),
            own("Novo perfil…", #selector(newSpace)),
            own("Navegação anônima", #selector(openPrivate), "n", [.command, .shift]),
            own("Reabrir aba fechada", #selector(reopenTab), "t", [.command, .shift]),
            .separator(),
            own("Importar links…", #selector(importLinks)),
            own("Exportar abas e perfis…", #selector(exportTabs)),
            .separator(),
            own("Fechar aba", #selector(closeTab), "w"),
            system("Fechar janela", #selector(NSWindow.performClose(_:)), "w", [.command, .shift]),
            .separator(),
            own("Salvar página como…", #selector(savePage), "s", [.command, .shift]),
            own("Copiar imagem da página", #selector(copySnapshot), "2", [.command, .shift]),
            own("Imprimir…", #selector(printPage), "p")
        ])

        add("Editar", [
            system("Desfazer", Selector(("undo:")), "z"),
            system("Refazer", Selector(("redo:")), "z", [.command, .shift]),
            .separator(),
            system("Recortar", #selector(NSText.cut(_:)), "x"),
            system("Copiar", #selector(NSText.copy(_:)), "c"),
            system("Colar", #selector(NSText.paste(_:)), "v"),
            system("Colar sem formatação", #selector(NSTextView.pasteAsPlainText(_:)), "v", [.command, .shift]),
            system("Selecionar tudo", #selector(NSText.selectAll(_:)), "a"),
            .separator(),
            own("Copiar endereço da página", #selector(copyAddress), "c", [.command, .shift]),
            own("Copiar endereço como Markdown", #selector(copyMarkdown), "c", [.command, .option, .shift]),
            own("Copiar endereço como citação", #selector(copyQuote), "c", [.command, .control, .shift]),
            .separator(),
            own("Buscar na página", #selector(findInPage), "f"),
            own("Buscar próximo", #selector(findNext), "g"),
            own("Buscar anterior", #selector(findPrevious), "g", [.command, .shift]),
            system("Ir para a seleção", #selector(NSTextView.centerSelectionInVisibleArea(_:)), "j"),
            .separator(),
            system("Mostrar ortografia e gramática", #selector(NSTextView.showGuessPanel(_:)), ":"),
            system("Verificar ortografia agora", #selector(NSText.checkSpelling(_:)), ";")
        ])

        add("Visualizar", [
            own("Modo foco", #selector(toggleFocus), "s"),
            own("Barra de navegação", #selector(toggleToolbar), "d", [.command, .shift]),
            .separator(),
            own("Ir para endereço", #selector(editAddress), "l"),
            own("Parar", #selector(stopLoading), "."),
            own("Recarregar", #selector(reloadPage), "r"),
            own("Recarregar sem cache", #selector(hardReload), "r", [.command, .shift]),
            own("Voltar", #selector(goBack), "["),
            alias(#selector(goBackOrLineStart), left),
            own("Avançar", #selector(goForward), "]"),
            alias(#selector(goForwardOrLineEnd), right),
            own("Histórico", #selector(showHistory), "y"),
            .separator(),
            own("Ampliar", #selector(zoomIn), "+"),
            alias(#selector(zoomIn), "="),  // ⌘+ sem precisar do Shift
            own("Reduzir", #selector(zoomOut), "-"),
            own("Tamanho original", #selector(zoomReset), "0"),
            .separator(),
            own("Inspetor da página", #selector(toggleInspector), "i", [.command, .option]),
            own("Console JavaScript", #selector(showConsole), "j", [.command, .option]),
            own("Inspecionar elemento", #selector(inspectElement), "c", [.command, .option]),
            own("Código-fonte", #selector(showSource), "u", [.command, .option]),
            .separator(),
            system("Tela cheia", #selector(NSWindow.toggleFullScreen(_:)), "f", [.command, .control])
        ])

        let numberedTabs: [NSMenuItem] = (1...9).map { number in
            let title = number == 9 ? "Última aba" : "Aba \(number)"
            return own(title, #selector(selectTabNumber(_:)), "\(number)", tag: number)
        }
        let tabItems: [NSMenuItem] = [
            own("Fixar ou desafixar aba", #selector(togglePin), "d"),
            own("Dividir tela", #selector(toggleSplit), "+", .control),
            own("Suspender abas em segundo plano", #selector(suspendBackground)),
            .separator(),
            own("Fechar abas não fixadas", #selector(closeUnpinned), "k", [.command, .shift]),
            .separator(),
            own("Próxima aba", #selector(nextTab), down, [.command, .option]),
            alias(#selector(nextTab), right, [.command, .control]),
            alias(#selector(nextTab), "]", [.command, .shift]),
            own("Aba anterior", #selector(previousTab), up, [.command, .option]),
            alias(#selector(previousTab), left, [.command, .control]),
            alias(#selector(previousTab), "[", [.command, .shift]),
            own("Abas recentes", #selector(nextRecentTab), "\t", .control),
            alias(#selector(previousRecentTab), "\t", [.control, .shift]),
            own("Próximo perfil", #selector(nextSpace), right, [.command, .option]),
            own("Perfil anterior", #selector(previousSpace), left, [.command, .option]),
            .separator()
        ]
        let numberedSpaces = (1...9).map { alias(#selector(selectSpaceNumber(_:)), "\($0)", .control, tag: $0) }
        add("Abas", tabItems + numberedTabs + numberedSpaces)

        add("Janela", [
            system("Minimizar", #selector(NSWindow.performMiniaturize(_:)), "m"),
            system("Zoom", #selector(NSWindow.performZoom(_:))),
            own("Pasta Downloads", #selector(openDownloads), "j", [.command, .shift])
        ])
        NSApp.windowsMenu = main.items.last?.submenu
        return main
    }

    func validateMenuItem(_ menuItem: NSMenuItem) -> Bool {
        guard let action = menuItem.action else { return true }
        let tab = activeTab
        switch action {
        case #selector(moveLittleToSpace):
            return little != nil && tab?.url != nil
        case #selector(togglePin):
            return little == nil && tab != nil
        // Mexem na janela principal; na rápida, mudariam algo que a pessoa não está vendo.
        case #selector(closeUnpinned), #selector(nextTab), #selector(previousTab), #selector(nextRecentTab),
             #selector(previousRecentTab), #selector(selectTabNumber), #selector(selectSpaceNumber),
             #selector(nextSpace), #selector(previousSpace):
            return little == nil
        case #selector(toggleSplit):
            guard little == nil, store.selectedTab != nil else { return false }
            menuItem.state = store.splitPartner != nil ? .on : .off
            return store.splitPartner != nil || store.visibleTabs.count > 1
        case #selector(toggleFocus):
            guard little == nil else { return false }
            menuItem.state = store.tabsVisible ? .off : .on
        case #selector(toggleToolbar):
            guard little == nil else { return false }
            menuItem.state = store.prefs.showsToolbar ? .on : .off
        case #selector(checkForUpdates):
            return updater.canCheck
        case #selector(stopLoading):
            return tab?.isLoading ?? false
        case #selector(closeTab):
            return tab != nil || settingsWindow?.isKeyWindow == true
        case #selector(goBack):
            return tab?.canGoBack ?? false
        case #selector(goForward):
            return tab?.canGoForward ?? false
        case #selector(reloadPage), #selector(hardReload), #selector(printPage),
             #selector(copyAddress), #selector(findInPage),
             #selector(zoomIn), #selector(zoomOut), #selector(zoomReset),
             #selector(findNext), #selector(findPrevious), #selector(copyMarkdown), #selector(copyQuote),
             #selector(savePage), #selector(copySnapshot), #selector(toggleInspector),
             #selector(showConsole), #selector(inspectElement), #selector(showSource):
            return tab != nil
        default:
            break
        }
        return true
    }

    // MARK: Ações

    /// Janela rápida em uso, se houver. Os comandos de página valem para ela.
    private var little: LittleWindow? { NSApp.keyWindow?.delegate as? LittleWindow }
    private var activeTab: Tab? { little?.tab ?? store.selectedTab }

    @objc private func newLittleWindow() { store.openLittleWindow() }
    @objc private func moveLittleToSpace() {
        if let little, let space = store.space(of: little.tab) { store.move(little, to: space.id) }
    }

    private func showWindow() { store.showWindow() }

    @objc private func newTab() {
        showWindow()
        store.commandMode = .newTab
    }

    @objc private func editAddress() {
        if let little { return little.isEditing = true }
        showWindow()
        store.commandMode = store.selectedTab == nil ? .newTab : .editAddress
    }

    @objc private func newSpace() {
        showWindow()
        if let name = Dialogs.text("Nome do novo perfil", button: "Criar") { store.addSpace(name: name) }
    }

    @objc private func openPrivate() {
        showWindow()
        store.openPrivateSpace()
    }

    @objc private func reopenTab() {
        showWindow()
        store.reopenClosedTab()
    }
    @objc private func closeTab() {
        // ⌘W na janela de Ajustes fecha os Ajustes, não a aba atrás dela.
        if let settingsWindow, settingsWindow.isKeyWindow {
            settingsWindow.close()
            return
        }
        if let tab = activeTab { store.close(tab) }
    }
    @objc private func toggleSplit() { store.toggleSplit() }
    @objc private func togglePin() { if let tab = store.selectedTab { store.togglePin(tab) } }
    @objc private func suspendBackground() { store.suspendAllBackgroundTabs() }
    @objc private func nextTab() { store.cycleTab(by: 1) }
    @objc private func previousTab() { store.cycleTab(by: -1) }
    @objc private func nextRecentTab() { stepSwitcher(by: 1) }
    @objc private func previousRecentTab() { stepSwitcher(by: -1) }
    private func stepSwitcher(by step: Int) {
        store.stepSwitcher(by: step)
        // Escolhido no menu com o mouse, não há ⌃ para soltar: troca na hora.
        if !NSEvent.modifierFlags.contains(.control) { store.commitSwitcher() }
    }
    @objc private func closeUnpinned() { store.closeUnpinnedTabs() }
    @objc private func selectSpaceNumber(_ sender: NSMenuItem) { store.selectSpace(number: sender.tag) }
    @objc private func nextSpace() { store.cycleSpace(by: 1) }
    @objc private func previousSpace() { store.cycleSpace(by: -1) }
    @objc private func selectTabNumber(_ sender: NSMenuItem) { store.selectTab(number: sender.tag) }

    @objc private func toggleFocus() { store.tabsVisible.toggle() }
    @objc private func reloadPage() { activeTab?.reload() }
    @objc private func hardReload() { 
        guard let tab = activeTab else { return }
        if tab.errorMessage == nil { tab.webView?.reloadFromOrigin() } else { tab.reload() }
    }
    @objc private func goBack() { activeTab?.webView?.goBack() }
    @objc private func goForward() { activeTab?.webView?.goForward() }
    /// Em um campo de texto, ⌘← e ⌘→ continuam levando o cursor ao início e ao fim da linha.
    @objc private func goBackOrLineStart() {
        if let text = NSApp.keyWindow?.firstResponder as? NSTextView { text.moveToLeftEndOfLine(nil) } else { goBack() }
    }
    @objc private func goForwardOrLineEnd() {
        if let text = NSApp.keyWindow?.firstResponder as? NSTextView { text.moveToRightEndOfLine(nil) } else { goForward() }
    }
    @objc private func stopLoading() { activeTab?.webView?.stopLoading() }
    @objc private func toggleToolbar() { store.prefs.showsToolbar.toggle() }
    @objc private func findInPage() {
        if let little { little.isFinding = true } else { store.isFinding = true }
    }
    @objc private func findNext() { find(backwards: false) }
    @objc private func findPrevious() { find(backwards: true) }
    private func find(backwards: Bool) {
        guard !store.findText.isEmpty else { return findInPage() }
        if let tab = activeTab { store.find(in: tab, backwards: backwards) }
    }

    @objc private func showHistory() {
        showWindow()
        store.commandMode = .history
    }

    @objc private func openDownloads() {
        NSWorkspace.shared.open(FileManager.default.urls(for: .downloadsDirectory, in: .userDomainMask)[0])
    }

    @objc private func toggleInspector() {
        let isVisible = inspector?.value(forKey: "isVisible") as? Bool ?? false
        inspect(isVisible ? "close" : "show")
    }
    @objc private func showConsole() { inspect("showConsole") }
    @objc private func showSource() { inspect("showResources") }
    @objc private func inspectElement() {
        inspect("show")
        inspect("toggleElementSelection")
    }

    /// O WebKit não tem API pública para abrir o inspetor. Se esta sumir, o atalho só deixa de agir.
    private var inspector: NSObject? {
        let getter = Selector(("_inspector"))
        guard let webView = activeTab?.webView, webView.responds(to: getter) else { return nil }
        return webView.perform(getter)?.takeUnretainedValue() as? NSObject
    }

    private func inspect(_ command: String) {
        guard let inspector, inspector.responds(to: Selector((command))) else { return }
        inspector.perform(Selector((command)))
    }

    @objc private func zoomIn() { zoom { min($0 + 0.1, 3) } }
    @objc private func zoomOut() { zoom { max($0 - 0.1, 0.5) } }
    @objc private func zoomReset() { zoom { _ in 1 } }

    private func zoom(_ change: (CGFloat) -> CGFloat) {
        guard let webView = activeTab?.webView else { return }
        webView.pageZoom = change(webView.pageZoom)
    }

    @objc private func copyAddress() {
        if let url = activeTab?.url { copy(url.absoluteString) }
    }

    @objc private func copyMarkdown() {
        if let tab = activeTab { copy(tab.markdownLink) }
    }

    /// Texto selecionado na página, seguido do link dela.
    @objc private func copyQuote() {
        guard let tab = activeTab else { return }
        tab.webView?.evaluateJavaScript("getSelection().toString()") { [weak self] result, _ in
            let lines = (result as? String ?? "").split(separator: "\n").map { "> \($0)\n" }
            self?.copy(lines.joined() + (lines.isEmpty ? "" : "\n") + tab.markdownLink)
        }
    }

    private func copy(_ text: String) {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(text, forType: .string)
    }

    @objc private func copySnapshot() {
        activeTab?.webView?.takeSnapshot(with: nil) { image, error in
            guard let image else {
                Dialogs.show("Não foi possível copiar a imagem", error?.localizedDescription ?? "")
                return
            }
            NSPasteboard.general.clearContents()
            NSPasteboard.general.writeObjects([image])
        }
    }

    @objc private func savePage() {
        guard let tab = activeTab, let webView = tab.webView else { return }
        let panel = NSSavePanel()
        panel.allowedContentTypes = [.webArchive]
        panel.nameFieldStringValue = tab.title.replacingOccurrences(of: "/", with: "-")
        guard panel.runModal() == .OK, let file = panel.url else { return }
        webView.createWebArchiveData { result in
            do {
                try result.get().write(to: file)
            } catch {
                Dialogs.show("Não foi possível salvar a página", error.localizedDescription)
            }
        }
    }

    @objc private func printPage() {
        guard let webView = activeTab?.webView else { return }
        let operation = webView.printOperation(with: NSPrintInfo.shared)
        operation.view?.frame = webView.bounds
        guard let owner = little?.window ?? window else { return }
        operation.runModal(for: owner, delegate: nil, didRun: nil, contextInfo: nil)
    }

    @objc private func clearData() { clearData(in: store) }

    private func clearData(in store: BrowserStore) {
        let name = store.currentSpace?.name ?? ""
        let message = "Apaga o histórico, os cookies e o cache deste perfil e dos que usam os mesmos logins. "
            + "Você sairá das contas conectadas. As abas continuam abertas."
        if Dialogs.confirm("Limpar dados do perfil “\(name)”?", message, button: "Limpar") { store.clearBrowsingData() }
    }

    @objc private func importLinks() {
        showWindow()
        let panel = NSOpenPanel()
        panel.message = "Escolha um arquivo com links (texto, HTML, favoritos exportados…)"
        guard panel.runModal() == .OK, let file = panel.url else { return }
        do {
            let links = try LinkImporter.loadLinks(from: file)
            guard !links.isEmpty else {
                Dialogs.show("Nenhum link encontrado", "O arquivo não contém endereços http ou https.")
                return
            }
            if Dialogs.confirm("Importar \(links.count) links?", "Eles entram no perfil “Importado”.", button: "Importar") {
                store.importLinks(links, into: "Importado")
            }
        } catch {
            Dialogs.show("Não foi possível ler o arquivo", error.localizedDescription)
        }
    }
}
