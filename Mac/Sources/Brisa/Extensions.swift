import AppKit
import Combine
import WebKit

/// Extensão instalada, como fica salva em extensions.json.
struct InstalledExtension: Codable, Identifiable {
    let id: UUID
    /// Pasta ou .zip dentro de Extensions/.
    let file: String
    var name: String
    var isEnabled = true
}

/// Extensões no formato do Chrome (manifest.json), rodando pelo WebKit.
/// Para elas, cada perfil é uma janela e cada janela rápida é um popup. O anônimo fica de fora.
@available(macOS 15.4, *)
@MainActor
final class ExtensionManager: NSObject, ObservableObject, WKWebExtensionControllerDelegate {
    let controller = WKWebExtensionController()
    @Published private(set) var installed: [InstalledExtension] = []
    @Published private(set) var isInstalling = false
    /// Extensões rodando agora, pela id da instalação.
    private(set) var contexts: [UUID: WKWebExtensionContext] = [:]
    /// Por que uma extensão não abriu.
    private var failures: [UUID: String] = [:]
    /// Botão clicado por último: o popup da extensão abre embaixo dele.
    private weak var popupAnchor: NSView?

    private unowned let store: BrowserStore
    private var tabAdapters: [UUID: ExtensionTab] = [:]
    private var windowAdapters: [UUID: ExtensionWindow] = [:]
    /// O que as extensões já sabem: onde está cada aba e quais janelas existem.
    private var announcedTabs: [UUID: (window: UUID, index: Int)] = [:]
    private var announcedWindows: Set<UUID> = []
    private var activeTabID: UUID?
    private var focusedWindowID: UUID?
    private var bag = Set<AnyCancellable>()

    private static let folder = Storage.folder.appendingPathComponent("Extensions", isDirectory: true)

    init(store: BrowserStore) {
        self.store = store
        super.init()
        controller.delegate = self
        installed = Storage.load([InstalledExtension].self, from: "extensions.json") ?? []
        store.shared.anyChange
            .merge(with: NotificationCenter.default.publisher(for: NSWindow.didBecomeKeyNotification).map { _ in })
            .debounce(for: .milliseconds(1), scheduler: DispatchQueue.main)
            .sink { [weak self] _ in self?.sync() }
            .store(in: &bag)
        sync()
        Task {
            for item in installed where item.isEnabled { await load(item) }
        }
    }

    var loadedContexts: [WKWebExtensionContext] {
        installed.filter(\.isEnabled).compactMap { contexts[$0.id] }
    }

    func problem(of item: InstalledExtension) -> String? {
        failures[item.id] ?? contexts[item.id]?.errors.first?.localizedDescription
    }

    // MARK: Instalar e remover

    /// Endereço da extensão na Chrome Web Store, ou só a id dela.
    func install(fromStore input: String) async {
        let id = input.split { "/?#&=".contains($0) }.map(String.init)
            .first { $0.count == 32 && $0.allSatisfy { $0 >= "a" && $0 <= "p" } }
        guard let id, let url = URL(string: "https://clients2.google.com/service/update2/crx?response=redirect"
            + "&prodversion=140.0&acceptformat=crx2,crx3&x=id%3D\(id)%26uc") else {
            Dialogs.show("Endereço não reconhecido",
                         "Cole o link da página da extensão, como chromewebstore.google.com/detail/nome/abcd…")
            return
        }
        isInstalling = true
        defer { isInstalling = false }
        do {
            let (file, response) = try await URLSession.shared.download(from: url)
            defer { try? FileManager.default.removeItem(at: file) }
            guard (response as? HTTPURLResponse)?.statusCode == 200 else { throw URLError(.badServerResponse) }
            await install(from: file)
        } catch {
            Dialogs.show("Não foi possível baixar a extensão", error.localizedDescription)
        }
    }

    /// Pasta com manifest.json, .zip ou .crx.
    func install(from source: URL) async {
        let id = UUID()
        let isFolder = (try? source.resourceValues(forKeys: [.isDirectoryKey]).isDirectory) == true
        let file = isFolder ? id.uuidString : id.uuidString + ".zip"
        let destination = Self.folder.appendingPathComponent(file)
        do {
            try FileManager.default.createDirectory(at: Self.folder, withIntermediateDirectories: true)
            if isFolder {
                try FileManager.default.copyItem(at: source, to: destination)
            } else {
                try Self.zipData(from: Data(contentsOf: source)).write(to: destination)
            }
            var item = InstalledExtension(id: id, file: file, name: "")
            let context = try await makeContext(item)
            item.name = context.webExtension.displayName ?? source.deletingPathExtension().lastPathComponent
            guard confirm(context.webExtension) else { throw CancellationError() }
            try controller.load(context)
            contexts[id] = context
            installed.append(item)
            save()
        } catch {
            try? FileManager.default.removeItem(at: destination)
            if !(error is CancellationError) {
                Dialogs.show("Não foi possível adicionar a extensão", error.localizedDescription)
            }
        }
    }

    /// Um .crx é um .zip com um cabeçalho na frente (versão 2 ou 3).
    static func zipData(from data: Data) throws -> Data {
        guard data.starts(with: Data("Cr24".utf8)) else { return data }
        func number(at offset: Int) -> Int {
            data[offset..<offset + 4].enumerated().reduce(0) { $0 | Int($1.element) << (8 * $1.offset) }
        }
        guard data.count >= 16 else { throw CocoaError(.fileReadCorruptFile) }
        let start = number(at: 4) == 3 ? 12 + number(at: 8) : 16 + number(at: 8) + number(at: 12)
        guard start < data.count else { throw CocoaError(.fileReadCorruptFile) }
        return data.subdata(in: start..<data.count)
    }

    func remove(_ item: InstalledExtension) {
        let context = contexts.removeValue(forKey: item.id)
        installed.removeAll { $0.id == item.id }
        failures[item.id] = nil
        save()
        try? FileManager.default.removeItem(at: Self.folder.appendingPathComponent(item.file))
        guard let context else { return }
        Task {
            // O que a extensão guardou vai junto.
            let types = WKWebExtensionController.allExtensionDataTypes
            if let record = await controller.dataRecord(ofTypes: types, for: context) {
                controller.removeData(ofTypes: types, from: [record]) {}
            }
            try? controller.unload(context)
        }
    }

    func setEnabled(_ isOn: Bool, for item: InstalledExtension) {
        guard let index = installed.firstIndex(where: { $0.id == item.id }) else { return }
        installed[index].isEnabled = isOn
        save()
        if isOn {
            let updated = installed[index]
            Task { await load(updated) }
        } else if let context = contexts.removeValue(forKey: item.id) {
            try? controller.unload(context)
        }
    }

    private func load(_ item: InstalledExtension) async {
        do {
            let context = try await makeContext(item)
            try controller.load(context)
            contexts[item.id] = context
            failures[item.id] = nil
        } catch {
            failures[item.id] = error.localizedDescription
        }
        objectWillChange.send()
    }

    private func makeContext(_ item: InstalledExtension) async throws -> WKWebExtensionContext {
        let webExtension = try await WKWebExtension(resourceBaseURL: Self.folder.appendingPathComponent(item.file))
        let context = WKWebExtensionContext(for: webExtension)
        // Endereço e identidade fixos: o que a extensão guardou continua lá na próxima vez.
        context.uniqueIdentifier = item.id.uuidString
        if let base = URL(string: "webkit-extension://\(item.id.uuidString.lowercased())/") { context.baseURL = base }
        context.isInspectable = true
        // A pessoa aceitou estas permissões ao instalar. As opcionais são pedidas na hora e valem até sair.
        for permission in webExtension.requestedPermissions {
            context.setPermissionStatus(.grantedExplicitly, for: permission)
        }
        for pattern in webExtension.allRequestedMatchPatterns {
            context.setPermissionStatus(.grantedExplicitly, for: pattern)
        }
        return context
    }

    private func save() {
        Storage.save(installed, to: "extensions.json")
    }

    // MARK: Permissões

    private static let permissionNames: [WKWebExtension.Permission: String] = [
        .tabs: "Ver as abas abertas e os endereços delas",
        .cookies: "Ler e mudar cookies",
        .webNavigation: "Saber quais páginas você abre",
        .webRequest: "Ver o tráfego dos sites",
        .declarativeNetRequest: "Bloquear ou mudar o conteúdo das páginas",
        .declarativeNetRequestWithHostAccess: "Bloquear ou mudar o conteúdo das páginas",
        .nativeMessaging: "Conversar com outros apps do Mac",
        .clipboardWrite: "Escrever na área de transferência"
    ]

    private func confirm(_ webExtension: WKWebExtension) -> Bool {
        var lines = webExtension.requestedPermissions.compactMap { Self.permissionNames[$0] }
        if let sites = describe(webExtension.allRequestedMatchPatterns) { lines.insert(sites, at: 0) }
        // Sem uma explicação pronta, mostra o nome técnico: nada do que ela pede pode ficar de fora.
        let others = webExtension.requestedPermissions.filter { Self.permissionNames[$0] == nil }.map(\.rawValue).sorted()
        if !others.isEmpty { lines.append("Outras permissões: " + others.joined(separator: ", ")) }
        let message = lines.isEmpty ? "Ela não pede nenhuma permissão especial."
            : "Ela poderá:\n" + Set(lines).sorted().map { "• \($0)" }.joined(separator: "\n")
        return Dialogs.confirm("Adicionar “\(webExtension.displayName ?? "extensão")”?", message,
                               button: "Adicionar extensão")
    }

    private func describe(_ patterns: Set<WKWebExtension.MatchPattern>) -> String? {
        if patterns.contains(where: { $0.matchesAllHosts || $0.matchesAllURLs }) {
            return "Ler e mudar seus dados em todos os sites"
        }
        let hosts = Set(patterns.compactMap(\.host)).sorted()
        guard !hosts.isEmpty else { return nil }
        let more = hosts.count > 5 ? " e mais \(hosts.count - 5)" : ""
        return "Ler e mudar seus dados em " + hosts.prefix(5).joined(separator: ", ") + more
    }

    private func ask(_ context: WKWebExtensionContext, for wishes: [String]) -> Bool {
        let name = context.webExtension.displayName ?? "Uma extensão"
        let message = Set(wishes).sorted().map { "• \($0)" }.joined(separator: "\n")
        return Dialogs.confirm("\(name) pede mais acesso", message, button: "Permitir")
    }

    // MARK: Abas e janelas, do jeito que as extensões enxergam

    func adapter(for tab: Tab) -> ExtensionTab {
        if let existing = tabAdapters[tab.id] { return existing }
        let adapter = ExtensionTab(tab: tab, manager: self)
        tabAdapters[tab.id] = adapter
        return adapter
    }

    func window(id: UUID) -> ExtensionWindow {
        if let existing = windowAdapters[id] { return existing }
        let adapter = ExtensionWindow(id: id, manager: self)
        windowAdapters[id] = adapter
        return adapter
    }

    /// A janela rápida usa a id da própria aba.
    private var openWindowIDs: [UUID] {
        store.spaces.filter { !$0.isPrivate }.map(\.id)
            + store.littleWindows.filter { !store.isPrivate($0.tab) }.map(\.tab.id)
    }

    private var focusedID: UUID? {
        if let little = NSApp.keyWindow?.delegate as? LittleWindow {
            return store.isPrivate(little.tab) ? nil : little.tab.id
        }
        guard let space = store.active.currentSpace, !space.isPrivate else { return nil }
        return space.id
    }

    func tabs(inWindow id: UUID) -> [Tab] {
        // Com as abas de todas as janelas do Brisa: para as extensões, cada perfil é uma janela.
        if let space = store.shared.spaces.first(where: { $0.id == id }) { return space.orderedTabs }
        return store.littleWindows.first { $0.tab.id == id }.map { [$0.tab] } ?? []
    }

    func activeTab(inWindow id: UUID) -> Tab? {
        if let space = store.window(showing: id).spaces.first(where: { $0.id == id }) {
            return space.tabs.first { $0.id == space.selectedTabID }
        }
        return store.littleWindows.first { $0.tab.id == id }?.tab
    }

    func windowID(of tab: Tab) -> UUID? {
        if store.littleWindows.contains(where: { $0.tab.id == tab.id }) {
            return store.isPrivate(tab) ? nil : tab.id
        }
        guard let space = store.space(of: tab), !space.isPrivate else { return nil }
        return space.id
    }

    func isLittle(_ windowID: UUID) -> Bool {
        store.littleWindows.contains { $0.tab.id == windowID }
    }

    func nsWindow(of windowID: UUID) -> NSWindow? {
        if let little = store.littleWindows.first(where: { $0.tab.id == windowID }) { return little.window }
        return store.window(showing: windowID).window
    }

    func focus(windowID: UUID) {
        if let little = store.littleWindows.first(where: { $0.tab.id == windowID }) {
            little.window.makeKeyAndOrderFront(nil)
        } else {
            let target = store.window(showing: windowID)
            target.selectSpace(windowID)
            target.showWindow()
        }
    }

    func activate(_ tab: Tab) {
        if let little = store.littleWindows.first(where: { $0.tab.id == tab.id }) {
            little.window.makeKeyAndOrderFront(nil)
        } else {
            store.select(tab)
            tab.owner?.showWindow()
        }
    }

    func close(_ tab: Tab) { store.close(tab) }
    func togglePin(_ tab: Tab) { store.togglePin(tab) }
    func load(_ url: URL, in tab: Tab) { store.load(url, in: tab) }
    func isShowing(_ tab: Tab) -> Bool { store.isShowing(tab) }

    /// Conta às extensões o que mudou desde a última vez: abas e janelas abertas, fechadas,
    /// levadas a outro perfil, e qual aba está na frente.
    private func sync() {
        var now: [UUID: (window: UUID, index: Int)] = [:]
        var byID: [UUID: Tab] = [:]
        let windowIDs = openWindowIDs
        for windowID in windowIDs {
            for (index, tab) in tabs(inWindow: windowID).enumerated() {
                now[tab.id] = (windowID, index)
                byID[tab.id] = tab
            }
        }
        let live = Set(windowIDs)

        for (tabID, place) in announcedTabs where now[tabID] == nil {
            if let adapter = tabAdapters.removeValue(forKey: tabID) {
                controller.didCloseTab(adapter, windowIsClosing: !live.contains(place.window))
            }
        }
        for windowID in announcedWindows where !live.contains(windowID) {
            controller.didCloseWindow(window(id: windowID))
            windowAdapters[windowID] = nil
        }
        for windowID in windowIDs where !announcedWindows.contains(windowID) {
            controller.didOpenWindow(window(id: windowID))
        }
        announcedWindows = live

        for (tabID, place) in now {
            guard let tab = byID[tabID] else { continue }
            if let old = announcedTabs[tabID] {
                // Mudar de lugar no mesmo perfil não é contado: só a troca de perfil.
                if old.window != place.window {
                    controller.didMoveTab(adapter(for: tab), from: old.index, in: windowAdapters[old.window])
                }
            } else {
                controller.didOpenTab(adapter(for: tab))
            }
        }
        announcedTabs = now

        let focused = focusedID
        if focused != focusedWindowID {
            controller.didFocusWindow(focused.map { window(id: $0) })
            focusedWindowID = focused
        }
        let active = focused.flatMap { activeTab(inWindow: $0) }
        if let active, active.id != activeTabID {
            controller.didActivateTab(adapter(for: active), previousActiveTab: activeTabID.flatMap { tabAdapters[$0] })
        }
        activeTabID = active?.id
    }

    // MARK: Botões

    func action(of context: WKWebExtensionContext, in tab: Tab) -> WKWebExtension.Action? {
        context.action(for: adapter(for: tab))
    }

    func performAction(_ context: WKWebExtensionContext, in tab: Tab, from anchor: NSView?) {
        popupAnchor = anchor
        context.performAction(for: adapter(for: tab))
    }

    func openOptions(_ context: WKWebExtensionContext) {
        guard let url = context.optionsPageURL else { return }
        store.active.newTab(url)
        store.active.showWindow()
    }

    // MARK: WKWebExtensionControllerDelegate

    func webExtensionController(_ controller: WKWebExtensionController,
                                openWindowsFor extensionContext: WKWebExtensionContext) -> [any WKWebExtensionWindow] {
        // Da frente para trás: a janela em uso primeiro.
        let ids = openWindowIDs
        let focused = focusedID
        return (ids.filter { $0 == focused } + ids.filter { $0 != focused }).map { window(id: $0) }
    }

    func webExtensionController(_ controller: WKWebExtensionController,
                                focusedWindowFor extensionContext: WKWebExtensionContext) -> (any WKWebExtensionWindow)? {
        focusedID.map { window(id: $0) }
    }

    func webExtensionController(_ controller: WKWebExtensionController,
                                openNewTabUsing configuration: WKWebExtension.TabConfiguration,
                                for extensionContext: WKWebExtensionContext,
                                completionHandler: @escaping ((any WKWebExtensionTab)?, (any Error)?) -> Void) {
        let windowID = (configuration.window as? ExtensionWindow)?.id
        let spaceID = store.spaces.contains { $0.id == windowID } ? windowID : nil
        let parent = (configuration.parentTab as? ExtensionTab)?.tab
        let target = parent?.owner ?? spaceID.map { store.window(showing: $0) } ?? store.active
        let tab = target.newTab(configuration.url ?? URL(string: "about:blank")!, select: configuration.shouldBeActive,
                                after: parent, in: spaceID)
        if configuration.shouldBePinned { store.togglePin(tab) }
        sync()
        completionHandler(adapter(for: tab), nil)
    }

    func webExtensionController(_ controller: WKWebExtensionController,
                                openNewWindowUsing configuration: WKWebExtension.WindowConfiguration,
                                for extensionContext: WKWebExtensionContext,
                                completionHandler: @escaping ((any WKWebExtensionWindow)?, (any Error)?) -> Void) {
        // Uma página vira janela rápida; várias viram abas do perfil atual, na janela em uso.
        let urls = configuration.tabURLs
        if urls.count > 1 {
            for (index, url) in urls.enumerated() { store.active.newTab(url, select: index == urls.count - 1) }
            sync()
            return completionHandler(focusedID.map { window(id: $0) }, nil)
        }
        store.active.openLittleWindow(urls.first)
        sync()
        completionHandler(store.littleWindows.last.map { window(id: $0.tab.id) }, nil)
    }

    func webExtensionController(_ controller: WKWebExtensionController,
                                openOptionsPageFor extensionContext: WKWebExtensionContext,
                                completionHandler: @escaping ((any Error)?) -> Void) {
        openOptions(extensionContext)
        completionHandler(nil)
    }

    func webExtensionController(_ controller: WKWebExtensionController,
                                promptForPermissions permissions: Set<WKWebExtension.Permission>,
                                in tab: (any WKWebExtensionTab)?,
                                for extensionContext: WKWebExtensionContext,
                                completionHandler: @escaping (Set<WKWebExtension.Permission>, Date?) -> Void) {
        let wishes = permissions.map { Self.permissionNames[$0] ?? $0.rawValue }
        completionHandler(ask(extensionContext, for: wishes) ? permissions : [], nil)
    }

    func webExtensionController(_ controller: WKWebExtensionController,
                                promptForPermissionToAccess urls: Set<URL>,
                                in tab: (any WKWebExtensionTab)?,
                                for extensionContext: WKWebExtensionContext,
                                completionHandler: @escaping (Set<URL>, Date?) -> Void) {
        let hosts = Set(urls.compactMap(\.host)).sorted()
        let wish = "Ler e mudar seus dados em " + hosts.joined(separator: ", ")
        completionHandler(ask(extensionContext, for: [wish]) ? urls : [], nil)
    }

    func webExtensionController(_ controller: WKWebExtensionController,
                                promptForPermissionMatchPatterns matchPatterns: Set<WKWebExtension.MatchPattern>,
                                in tab: (any WKWebExtensionTab)?,
                                for extensionContext: WKWebExtensionContext,
                                completionHandler: @escaping (Set<WKWebExtension.MatchPattern>, Date?) -> Void) {
        let wish = describe(matchPatterns) ?? "Ler e mudar seus dados em alguns sites"
        completionHandler(ask(extensionContext, for: [wish]) ? matchPatterns : [], nil)
    }

    func webExtensionController(_ controller: WKWebExtensionController, didUpdate action: WKWebExtension.Action,
                                forExtensionContext context: WKWebExtensionContext) {
        objectWillChange.send()
    }

    func webExtensionController(_ controller: WKWebExtensionController,
                                presentActionPopup action: WKWebExtension.Action,
                                for context: WKWebExtensionContext,
                                completionHandler: @escaping ((any Error)?) -> Void) {
        guard let popover = action.popupPopover else { return completionHandler(CocoaError(.featureUnsupported)) }
        if let anchor = popupAnchor, anchor.window?.isVisible == true {
            popover.show(relativeTo: anchor.bounds, of: anchor, preferredEdge: anchor.isFlipped ? .maxY : .minY)
        } else if let view = NSApp.keyWindow?.contentView ?? store.active.window?.contentView {
            // Aberto pela própria extensão, sem clique: no canto de cima, à direita.
            let top = view.isFlipped ? 0 : view.bounds.maxY - 40
            popover.show(relativeTo: NSRect(x: view.bounds.maxX - 60, y: top, width: 40, height: 40), of: view,
                         preferredEdge: view.isFlipped ? .maxY : .minY)
        } else {
            return completionHandler(CocoaError(.featureUnsupported))
        }
        completionHandler(nil)
    }
}

/// Uma aba do Brisa, para as extensões.
@available(macOS 15.4, *)
@MainActor
final class ExtensionTab: NSObject, WKWebExtensionTab {
    weak var tab: Tab?
    private unowned let manager: ExtensionManager
    private var bag = Set<AnyCancellable>()

    init(tab: Tab, manager: ExtensionManager) {
        self.tab = tab
        self.manager = manager
        super.init()
        watch(tab.$title, .title)
        watch(tab.$url, .URL)
        watch(tab.$isLoading, .loading)
        watch(tab.$isPinned, .pinned)
    }

    /// O @Published avisa antes de mudar: a extensão pergunta o valor novo na volta seguinte.
    private func watch<Value: Equatable>(_ publisher: Published<Value>.Publisher,
                                         _ property: WKWebExtension.TabChangedProperties) {
        publisher.removeDuplicates().dropFirst().receive(on: DispatchQueue.main).sink { [weak self] _ in
            guard let self else { return }
            self.manager.controller.didChangeTabProperties(property, for: self)
        }.store(in: &bag)
    }

    private var windowID: UUID? { tab.flatMap { manager.windowID(of: $0) } }

    func window(for context: WKWebExtensionContext) -> (any WKWebExtensionWindow)? {
        windowID.map { manager.window(id: $0) }
    }

    func indexInWindow(for context: WKWebExtensionContext) -> Int {
        guard let tab, let windowID else { return 0 }
        return manager.tabs(inWindow: windowID).firstIndex { $0.id == tab.id } ?? 0
    }

    func parentTab(for context: WKWebExtensionContext) -> (any WKWebExtensionTab)? {
        tab?.opener.map { manager.adapter(for: $0) }
    }

    func webView(for context: WKWebExtensionContext) -> WKWebView? { tab?.webView }
    func title(for context: WKWebExtensionContext) -> String? { tab?.title }
    func url(for context: WKWebExtensionContext) -> URL? { tab?.url }
    func isPinned(for context: WKWebExtensionContext) -> Bool { tab?.isPinned ?? false }
    func isLoadingComplete(for context: WKWebExtensionContext) -> Bool { !(tab?.isLoading ?? false) }
    func size(for context: WKWebExtensionContext) -> CGSize { tab?.webView?.bounds.size ?? .zero }
    func zoomFactor(for context: WKWebExtensionContext) -> Double { Double(tab?.webView?.pageZoom ?? 1) }

    func isSelected(for context: WKWebExtensionContext) -> Bool {
        guard let tab, let windowID else { return false }
        return manager.activeTab(inWindow: windowID)?.id == tab.id || manager.isShowing(tab)
    }

    func setPinned(_ pinned: Bool, for context: WKWebExtensionContext,
                   completionHandler: @escaping ((any Error)?) -> Void) {
        if let tab, tab.isPinned != pinned { manager.togglePin(tab) }
        completionHandler(nil)
    }

    func setZoomFactor(_ zoomFactor: Double, for context: WKWebExtensionContext,
                       completionHandler: @escaping ((any Error)?) -> Void) {
        tab?.webView?.pageZoom = CGFloat(zoomFactor)
        completionHandler(nil)
    }

    func loadURL(_ url: URL, for context: WKWebExtensionContext, completionHandler: @escaping ((any Error)?) -> Void) {
        if let tab { manager.load(url, in: tab) }
        completionHandler(nil)
    }

    func reload(fromOrigin: Bool, for context: WKWebExtensionContext,
                completionHandler: @escaping ((any Error)?) -> Void) {
        if fromOrigin, tab?.errorMessage == nil { tab?.webView?.reloadFromOrigin() } else { tab?.reload() }
        completionHandler(nil)
    }

    func goBack(for context: WKWebExtensionContext, completionHandler: @escaping ((any Error)?) -> Void) {
        tab?.webView?.goBack()
        completionHandler(nil)
    }

    func goForward(for context: WKWebExtensionContext, completionHandler: @escaping ((any Error)?) -> Void) {
        tab?.webView?.goForward()
        completionHandler(nil)
    }

    func activate(for context: WKWebExtensionContext, completionHandler: @escaping ((any Error)?) -> Void) {
        if let tab { manager.activate(tab) }
        completionHandler(nil)
    }

    func close(for context: WKWebExtensionContext, completionHandler: @escaping ((any Error)?) -> Void) {
        if let tab { manager.close(tab) }
        completionHandler(nil)
    }

    /// Para extensões de captura de tela (captureVisibleTab).
    func takeSnapshot(using configuration: WKSnapshotConfiguration, for context: WKWebExtensionContext,
                      completionHandler: @escaping (NSImage?, (any Error)?) -> Void) {
        guard let webView = tab?.webView else { return completionHandler(nil, CocoaError(.featureUnsupported)) }
        webView.takeSnapshot(with: configuration) { image, error in completionHandler(image, error) }
    }
}

/// Um perfil, ou uma janela rápida, para as extensões.
@available(macOS 15.4, *)
@MainActor
final class ExtensionWindow: NSObject, WKWebExtensionWindow {
    let id: UUID
    private unowned let manager: ExtensionManager

    init(id: UUID, manager: ExtensionManager) {
        self.id = id
        self.manager = manager
    }

    func tabs(for context: WKWebExtensionContext) -> [any WKWebExtensionTab] {
        manager.tabs(inWindow: id).map { manager.adapter(for: $0) }
    }

    func activeTab(for context: WKWebExtensionContext) -> (any WKWebExtensionTab)? {
        manager.activeTab(inWindow: id).map { manager.adapter(for: $0) }
    }

    func windowType(for context: WKWebExtensionContext) -> WKWebExtension.WindowType {
        manager.isLittle(id) ? .popup : .normal
    }

    func windowState(for context: WKWebExtensionContext) -> WKWebExtension.WindowState {
        guard let window = manager.nsWindow(of: id) else { return .normal }
        if window.isMiniaturized { return .minimized }
        if window.styleMask.contains(.fullScreen) { return .fullscreen }
        return window.isZoomed ? .maximized : .normal
    }

    func isPrivate(for context: WKWebExtensionContext) -> Bool { false }

    func frame(for context: WKWebExtensionContext) -> CGRect { manager.nsWindow(of: id)?.frame ?? .null }

    func screenFrame(for context: WKWebExtensionContext) -> CGRect {
        (manager.nsWindow(of: id)?.screen ?? NSScreen.main)?.frame ?? .null
    }

    func focus(for context: WKWebExtensionContext, completionHandler: @escaping ((any Error)?) -> Void) {
        manager.focus(windowID: id)
        completionHandler(nil)
    }

    /// Só a janela rápida fecha: um perfil não some porque uma extensão pediu.
    func close(for context: WKWebExtensionContext, completionHandler: @escaping ((any Error)?) -> Void) {
        guard manager.isLittle(id), let tab = manager.activeTab(inWindow: id) else {
            return completionHandler(CocoaError(.featureUnsupported))
        }
        manager.close(tab)
        completionHandler(nil)
    }
}
