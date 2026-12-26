import AppKit
import Combine
import WebKit

enum CommandMode: Equatable {
    case newTab
    case editAddress
    case history
}

enum Suggestion: Identifiable {
    case tab(Tab)
    case history(HistoryEntry)

    var id: String {
        switch self {
        case .tab(let tab): return "tab-\(tab.id)"
        case .history(let entry): return "history-\(entry.url)"
        }
    }
}

/// O que todas as janelas dividem: perfis, abas, janelas rápidas e históricos.
@MainActor
final class SharedState: ObservableObject {
    /// Com as abas de todas as janelas. Cada uma mostra só as dela, em `BrowserStore.spaces`.
    @Published var spaces: [Space] = []
    @Published var littleWindows: [LittleWindow] = []
    /// Uma por janela. A primeira é a principal, que existe enquanto o Brisa estiver aberto.
    var windows: [BrowserStore] = []
    /// Janela usada por último.
    weak var lastUsed: BrowserStore?
    /// Algo mudou em alguma janela.
    let anyChange = PassthroughSubject<Void, Never>()

    let prefs = Preferences()
    let downloads = DownloadManager()
    let blocker = ContentBlocker()
    let favicons = Favicons()
    let webDelegate = WebDelegate()

    /// Abre a janela de Ajustes; definido pelo AppDelegate.
    var openSettings: (SettingsPane) -> Void = { _ in }

    var histories: [String: History] = [:]
    var dataStores: [UUID: WKWebsiteDataStore] = [:]
    var privateDataStore = WKWebsiteDataStore.nonPersistent()
    var closedTabs: [(url: URL, title: String, spaceID: UUID)] = []
    var saveTask: Task<Void, Never>?
    /// Guardado sem tipo: o tipo só existe no macOS 15.4 ou mais novo.
    var extensionManager: AnyObject?
}

/// Estado do navegador: perfis, abas, seleção, suspensão e sessão salva. Há um por janela.
@MainActor
final class BrowserStore: ObservableObject {
    let shared: SharedState
    /// A janela deste estado; definida pela BrowserWindow.
    weak var window: NSWindow?

    @Published private(set) var currentSpaceID: UUID
    /// A aba escolhida em cada perfil, nesta janela.
    @Published private var selection: [UUID: UUID] = [:]
    @Published var commandMode: CommandMode?
    @Published var isFinding = false
    @Published var findText = ""
    @Published private(set) var findFailed = false
    /// Abas recentes do ⌃Tab, da mais nova para a mais antiga, e a destacada.
    struct Switcher {
        let tabs: [Tab]
        var index = 0
    }
    @Published private(set) var switcher: Switcher?
    @Published var showsProfiles = false
    /// Desligado é o modo foco: as abas só aparecem ao encostar o mouse na borda.
    @Published var tabsVisible: Bool {
        didSet { UserDefaults.standard.set(tabsVisible, forKey: "sidebarVisible") }
    }
    /// Sentido da última troca de perfil, para a animação acompanhar.
    private(set) var movedForward = true

    var prefs: Preferences { shared.prefs }
    var downloads: DownloadManager { shared.downloads }
    var blocker: ContentBlocker { shared.blocker }
    var favicons: Favicons { shared.favicons }
    var openSettings: (SettingsPane) -> Void { shared.openSettings }
    var littleWindows: [LittleWindow] { shared.littleWindows }

    private var bag = Set<AnyCancellable>()
    private var idleTimer: AnyCancellable?
    private var memoryPressure: DispatchSourceMemoryPressure?

    @available(macOS 15.4, *)
    var extensions: ExtensionManager {
        if let manager = shared.extensionManager as? ExtensionManager { return manager }
        let manager = ExtensionManager(store: main)
        shared.extensionManager = manager
        return manager
    }

    // MARK: Início

    /// A janela principal, com a sessão salva.
    init() {
        shared = SharedState()
        tabsVisible = UserDefaults.standard.object(forKey: "sidebarVisible") as? Bool ?? true

        var restored: [Space] = []
        var selected: [UUID: UUID] = [:]
        let saved = Storage.load(SavedSession.self, from: "session.json")
        for (index, savedSpace) in (saved?.spaces ?? []).enumerated() {
            let colors = ProfileColor.allCases
            var space = Space(
                id: savedSpace.id ?? UUID(),
                name: savedSpace.name,
                color: savedSpace.color ?? colors[index % colors.count],
                symbol: savedSpace.symbol ?? Space.symbols[index % Space.symbols.count],
                hasOwnLogins: savedSpace.hasOwnLogins ?? false
            )
            space.tabs = savedSpace.tabs.map { tab in
                Tab(url: tab.url.flatMap { URL(string: $0) }, title: tab.title, isPinned: tab.isPinned,
                    homeURL: tab.homeURL.flatMap { URL(string: $0) }, icon: tab.icon.flatMap { SiteIcon(data: $0) })
            }
            if let index = savedSpace.selectedIndex, space.tabs.indices.contains(index) {
                selected[space.id] = space.tabs[index].id
            }
            let tabs = space.tabs
            space.splits = (savedSpace.splits ?? []).compactMap { pair in
                guard pair.count == 2, pair[0] != pair[1], pair.allSatisfy(tabs.indices.contains) else { return nil }
                return TabPair(left: tabs[pair[0]].id, right: tabs[pair[1]].id)
            }
            restored.append(space)
        }
        if restored.isEmpty { restored = [Space(name: "Pessoal")] }
        let index = saved?.currentIndex ?? 0
        currentSpaceID = restored[restored.indices.contains(index) ? index : 0].id
        selection = selected
        restored.flatMap { $0.tabs }.forEach { $0.owner = self }
        shared.spaces = restored
        shared.webDelegate.store = self
        join()
        // Antes da primeira página, para todas já nascerem com as extensões.
        if #available(macOS 15.4, *) { _ = extensions }
    }

    /// Outra janela, com os mesmos perfis. Começa vazia: a aba dela chega em `start(with:)`.
    init(sharing other: BrowserStore) {
        shared = other.shared
        tabsVisible = other.tabsVisible
        currentSpaceID = other.currentSpaceID
        join()
    }

    private func join() {
        shared.windows.append(self)
        shared.objectWillChange.sink { [weak self] _ in self?.objectWillChange.send() }.store(in: &bag)
        objectWillChange.sink { [shared] _ in shared.anyChange.send() }.store(in: &bag)
    }

    /// Chamado quando a janela está pronta.
    func start() {
        idleTimer = Timer.publish(every: 60, tolerance: 15, on: .main, in: .common)
            .autoconnect()
            .sink { [weak self] _ in self?.suspendIdleTabs() }

        let source = DispatchSource.makeMemoryPressureSource(eventMask: [.warning, .critical], queue: .main)
        source.setEventHandler { [weak self] in
            Task { @MainActor [weak self] in self?.suspendAllBackgroundTabs() }
        }
        source.resume()
        memoryPressure = source

        if selectedTab == nil { commandMode = .newTab }
        Task {
            await blocker.prepare()
            applyBlocker()
            // Só as abas visíveis são carregadas, já com o bloqueador; as outras esperam o clique.
            wakeShown()
            expireHistory()
            if await blocker.updateIfNeeded() { applyBlocker() }
        }
    }

    // MARK: Consultas

    /// De todas as janelas.
    var allTabs: [Tab] { shared.spaces.flatMap { $0.tabs } + littleWindows.map { $0.tab } }

    private var ownTabs: [Tab] { shared.spaces.flatMap { $0.tabs }.filter { $0.owner === self } }

    /// Perfis só com as abas desta janela, e a escolhida nela.
    var spaces: [Space] { shared.spaces.map { own($0) } }

    var currentSpace: Space? { shared.spaces.first { $0.id == currentSpaceID }.map { own($0) } }

    private func own(_ space: Space) -> Space {
        var space = space
        space.tabs.removeAll { $0.owner !== self }
        space.selectedTabID = selection[space.id]
        return space
    }

    var selectedTab: Tab? {
        guard let space = currentSpace else { return nil }
        return space.tabs.first { $0.id == space.selectedTabID }
    }

    /// Abas na ordem em que aparecem na barra lateral.
    var visibleTabs: [Tab] { currentSpace?.orderedTabs ?? [] }

    /// A aba ao lado da selecionada, quando a tela está dividida.
    var splitPartner: Tab? { selectedTab.flatMap { partner(of: $0) } }

    func partner(of tab: Tab) -> Tab? {
        guard let place = locate(tab), let pair = shared.spaces[place.space].pair(of: tab.id) else { return nil }
        let id = pair.partner(of: tab.id)
        return shared.spaces[place.space].tabs.first { $0.id == id }
    }

    /// Aba na tela agora, em qualquer janela: a selecionada ou a que está ao lado dela.
    func isShowing(_ tab: Tab) -> Bool {
        if let owner = tab.owner, owner !== self { return owner.isShowing(tab) }
        return tab.id == selectedTab?.id || tab.id == splitPartner?.id
    }

    func tab(for webView: WKWebView) -> Tab? {
        allTabs.first { $0.webView === webView }
    }

    func isPrivate(_ tab: Tab) -> Bool {
        space(of: tab)?.isPrivate ?? false
    }

    /// Perfil da aba, esteja ela em uma lista ou na janela rápida.
    func space(of tab: Tab) -> Space? {
        if let place = locate(tab) { return shared.spaces[place.space] }
        guard let little = littleWindow(of: tab) else { return nil }
        return shared.spaces.first { $0.id == little.spaceID } ?? currentSpace
    }

    private func littleWindow(of tab: Tab) -> LittleWindow? {
        littleWindows.first { $0.tab.id == tab.id }
    }

    private func locate(_ tab: Tab) -> (space: Int, tab: Int)? {
        for (spaceIndex, space) in shared.spaces.enumerated() {
            if let tabIndex = space.tabs.firstIndex(where: { $0.id == tab.id }) {
                return (spaceIndex, tabIndex)
            }
        }
        return nil
    }

    private var currentIndex: Int {
        shared.spaces.firstIndex { $0.id == currentSpaceID } ?? 0
    }

    // MARK: Várias janelas

    private var main: BrowserStore { shared.windows[0] }
    var isMain: Bool { main === self }

    /// Janela usada por último.
    var active: BrowserStore { shared.lastUsed ?? main }

    /// A janela em uso, se estiver neste perfil; senão, outra que esteja nele; senão, a principal.
    func window(showing spaceID: UUID) -> BrowserStore {
        ([active] + shared.windows).first { $0.currentSpaceID == spaceID } ?? main
    }

    /// Traz esta janela para a frente.
    func showWindow() { window?.makeKeyAndOrderFront(nil) }

    /// É a única aba da janela, contando todos os perfis.
    func isAlone(_ tab: Tab) -> Bool { ownTabs.allSatisfy { $0 === tab } }

    /// As abas saíram todas daqui, e há outra janela aberta.
    var isEmpty: Bool { shared.windows.count > 1 && ownTabs.isEmpty }

    /// Como em outros navegadores, uma janela sem abas só fica aberta se for a única.
    private func closeIfEmpty() {
        guard isEmpty else { return }
        // Depois: a aba que saiu ainda está sendo entregue à outra janela.
        Task { @MainActor [weak self] in
            guard let self, self.isEmpty else { return }
            self.window?.close()
        }
    }

    /// A janela acabou de abrir para esta aba, que vem de outra.
    func start(with tab: Tab) {
        if let space = space(of: tab) { currentSpaceID = space.id }
        take(tab)
        select(tab)
    }

    /// A aba arrastada pode cair no perfil da tela? Anônimas e comuns não se misturam.
    func canTake(_ tab: Tab) -> Bool {
        tab.owner === self || isPrivate(tab) == (currentSpace?.isPrivate ?? false)
    }

    /// Traz a aba de outra janela, com a página como está.
    private func take(_ tab: Tab) {
        guard let origin = tab.owner, origin !== self, let place = locate(tab) else { return }
        let spaceID = shared.spaces[place.space].id
        let wasSelected = origin.selection[spaceID] == tab.id
        let next = origin.next(after: tab)
        shared.spaces[place.space].splits.removeAll { $0.contains(tab.id) }
        origin.switcher = nil
        tab.owner = self
        if wasSelected {
            origin.isFinding = false
            origin.selection[spaceID] = next?.id
            if origin.currentSpaceID == spaceID { origin.wakeShown() }
        }
        scheduleSave()
        origin.closeIfEmpty()
    }

    /// Traz a aba para esta janela e para o perfil da tela. Devolve true se ela veio de outra.
    private func takeHere(_ tab: Tab) -> Bool {
        guard tab.owner !== self else { return false }
        take(tab)
        move(tab, to: currentSpaceID)
        return true
    }

    /// A pessoa fechou esta janela. As abas fecham com ela e voltam com ⇧⌘T; as fixadas vão para a principal,
    /// que nunca sai: fechada, ela só se esconde.
    func leave() {
        guard !isMain else { return }
        let main = self.main
        isFinding = false
        switcher = nil
        for little in littleWindows where little.tab.owner === self { little.tab.owner = main }
        let hadPrivate = ownTabs.contains { isPrivate($0) }
        for tab in ownTabs {
            guard let place = locate(tab) else { continue }
            if tab.isPinned {
                tab.returnHome()
                tab.owner = main
                continue
            }
            shared.spaces[place.space].splits.removeAll { $0.contains(tab.id) }
            rememberClosed(tab, in: shared.spaces[place.space])
            shared.spaces[place.space].tabs.remove(at: place.tab)
            tab.discard()
        }
        shared.windows.removeAll { $0 === self }
        if shared.lastUsed === self { shared.lastUsed = nil }
        // Eram as últimas abas anônimas: a sessão termina.
        if hadPrivate, let space = shared.spaces.first(where: { $0.isPrivate }), space.tabs.isEmpty {
            main.deleteSpace(space.id)
        }
        // As fixadas mudaram de janela sem mudar de lugar: avisa a principal.
        shared.objectWillChange.send()
        main.scheduleSave()
    }

    // MARK: Abas

    @discardableResult
    func newTab(_ url: URL, select: Bool = true, after neighbor: Tab? = nil, in spaceID: UUID? = nil) -> Tab {
        let tab = Tab(url: url)
        insert(tab, after: neighbor, in: spaceID)
        if select {
            self.select(tab)
            if let neighbor, littleWindow(of: neighbor) != nil { showWindow() }
        } else {
            wake(tab)
        }
        scheduleSave()
        return tab
    }

    private func insert(_ tab: Tab, after neighbor: Tab?, in spaceID: UUID? = nil) {
        tab.owner = self
        if let neighbor, let place = locate(neighbor) {
            shared.spaces[place.space].tabs.insert(tab, at: place.tab + 1)
        } else {
            let owner = spaceID ?? neighbor.flatMap { space(of: $0) }?.id
            let index = shared.spaces.firstIndex { $0.id == owner } ?? currentIndex
            shared.spaces[index].tabs.append(tab)
        }
    }

    func select(_ tab: Tab) {
        guard let place = locate(tab) else { return }
        // Está em outra janela: é ela que vem para a frente.
        if let owner = tab.owner, owner !== self {
            owner.select(tab)
            owner.showWindow()
            return
        }
        selectedTab?.lastActive = Date()
        isFinding = false
        currentSpaceID = shared.spaces[place.space].id
        selection[currentSpaceID] = tab.id
        wakeShown()
        scheduleSave()
    }

    // MARK: Dividir tela

    /// Põe `other` à direita de `tab`, desfazendo pares anteriores das duas.
    func split(_ tab: Tab, with other: Tab) {
        guard tab.id != other.id, let place = locate(tab), let otherPlace = locate(other),
              place.space == otherPlace.space, tab.owner === other.owner else { return }
        shared.spaces[place.space].splits.removeAll { $0.contains(tab.id) || $0.contains(other.id) }
        shared.spaces[place.space].splits.append(TabPair(left: tab.id, right: other.id))
        select(other)
    }

    func unsplit(_ tab: Tab) {
        guard let place = locate(tab) else { return }
        shared.spaces[place.space].splits.removeAll { $0.contains(tab.id) }
        scheduleSave()
    }

    /// Desfaz a divisão ou põe ao lado a aba usada por último.
    func toggleSplit() {
        guard let tab = selectedTab else { return }
        if splitPartner != nil { return unsplit(tab) }
        let recent = visibleTabs.filter { $0.id != tab.id }.max { $0.lastActive < $1.lastActive }
        if let recent { split(tab, with: recent) }
    }

    /// Aba arrastada sobre outra: no meio, divide a tela com ela; na borda, muda de lugar, adotando a seção
    /// dela, e, se sair de perto do seu par, desfaz a divisão.
    func dropTab(_ tab: Tab, on target: Tab, at zone: TabDropZone) {
        guard tab.id != target.id, locate(tab) != nil, canTake(tab) else { return }
        let isNew = takeHere(tab)
        if zone == .split {
            if partner(of: target)?.id != tab.id { split(target, with: tab) }
            return
        }
        if partner(of: tab)?.id != target.id { unsplit(tab) }
        guard let origin = locate(tab), let goal = locate(target), origin.space == goal.space else { return }
        shared.spaces[goal.space].tabs.remove(at: origin.tab)
        tab.isPinned = target.isPinned
        let index = shared.spaces[goal.space].tabs.firstIndex { $0.id == target.id } ?? 0
        shared.spaces[goal.space].tabs.insert(tab, at: zone == .after ? index + 1 : index)
        finishDrop(tab, isNew: isNew)
    }

    /// Aba arrastada para um espaço vazio da lista: sai do par e, se vier da outra seção, é fixada ou desafixada.
    func dropTab(_ tab: Tab, pinned isPinned: Bool) {
        guard locate(tab) != nil, canTake(tab) else { return }
        let isNew = takeHere(tab)
        if partner(of: tab) != nil { unsplit(tab) }
        guard isNew || tab.isPinned != isPinned, let place = locate(tab) else { return }
        shared.spaces[place.space].tabs.remove(at: place.tab)
        tab.isPinned = isPinned
        shared.spaces[place.space].tabs.append(tab)
        finishDrop(tab, isNew: isNew)
    }

    private func finishDrop(_ tab: Tab, isNew: Bool) {
        if isNew {
            select(tab)
            showWindow()
        }
        scheduleSave()
    }

    /// Clique em uma das páginas divididas: ela passa a receber o teclado.
    func focusPane(_ webView: WKWebView) {
        guard let tab = tab(for: webView), tab.id == splitPartner?.id else { return }
        select(tab)
    }

    func close(_ tab: Tab, remember: Bool = true) {
        if let little = littleWindow(of: tab) {
            little.isRemembered = remember
            little.window.close()
            return
        }
        guard let place = locate(tab) else { return }
        if let owner = tab.owner, owner !== self { return owner.close(tab, remember: remember) }
        let space = shared.spaces[place.space]
        let wasSelected = selection[space.id] == tab.id
        let next = self.next(after: tab)
        shared.spaces[place.space].splits.removeAll { $0.contains(tab.id) }

        if tab.isPinned {
            // Como no Arc: fechar uma aba fixada só a descarrega.
            tab.returnHome()
        } else {
            if remember { rememberClosed(tab, in: space) }
            shared.spaces[place.space].tabs.remove(at: place.tab)
            tab.discard()
        }

        if wasSelected {
            selection[space.id] = next?.id
            if let next, space.id == currentSpaceID { wake(next) }
        }
        // Fechar a última aba anônima encerra a sessão e apaga os cookies dela.
        if space.isPrivate, shared.spaces[place.space].tabs.isEmpty { deleteSpace(space.id) }
        scheduleSave()
        closeIfEmpty()
    }

    /// Quem é escolhida quando esta aba sai da janela.
    private func next(after tab: Tab) -> Tab? {
        guard let place = locate(tab) else { return nil }
        // Vizinha na ordem visual, para a seleção não pular para longe.
        let ordered = own(shared.spaces[place.space]).orderedTabs
        let position = ordered.firstIndex { $0.id == tab.id } ?? 0
        let others = ordered.filter { $0.id != tab.id && !$0.isPinned }
        let following = ordered.dropFirst(position + 1).first { !$0.isPinned }
        return partner(of: tab) ?? tab.opener.flatMap { opener in ordered.first { $0.id == opener.id } }
            ?? following ?? others.last
    }

    private func rememberClosed(_ tab: Tab, in space: Space) {
        guard !space.isPrivate, let url = tab.url else { return }
        shared.closedTabs.append((url, tab.title, space.id))
        if shared.closedTabs.count > 100 { shared.closedTabs.removeFirst() }
    }

    /// ⇧⌘K. As abas fechadas voltam, uma a uma, com ⇧⌘T.
    func closeUnpinnedTabs() {
        let tabs = visibleTabs.filter { !$0.isPinned }
        // A selecionada por último: fechá-la antes carregaria as vizinhas à toa.
        for tab in tabs where tab.id != selectedTab?.id { close(tab) }
        if let tab = selectedTab, !tab.isPinned { close(tab) }
    }

    func returnHome(_ tab: Tab) {
        tab.returnHome()
        if tab.id == selectedTab?.id { wake(tab) }
        scheduleSave()
    }

    func updateHome(_ tab: Tab) {
        tab.homeURL = tab.url
        scheduleSave()
    }

    func reopenClosedTab() {
        guard let last = shared.closedTabs.popLast() else { return }
        if shared.spaces.contains(where: { $0.id == last.spaceID }) { currentSpaceID = last.spaceID }
        newTab(last.url).title = last.title
    }

    func togglePin(_ tab: Tab) {
        tab.isPinned.toggle()
        shared.objectWillChange.send()
        scheduleSave()
    }

    func move(_ tab: Tab, to spaceID: UUID) {
        guard let place = locate(tab),
              let target = shared.spaces.firstIndex(where: { $0.id == spaceID }),
              target != place.space,
              shared.spaces[target].isPrivate == shared.spaces[place.space].isPrivate else { return }
        let origin = shared.spaces[place.space].id
        let wasSelected = selection[origin] == tab.id
        // Com logins diferentes, a página precisa renascer com os cookies do destino.
        if dataStore(for: shared.spaces[place.space]) !== dataStore(for: shared.spaces[target]) { tab.suspend() }
        shared.spaces[place.space].splits.removeAll { $0.contains(tab.id) }
        shared.spaces[place.space].tabs.remove(at: place.tab)
        shared.spaces[target].tabs.append(tab)
        if wasSelected {
            let next = own(shared.spaces[place.space]).tabs.last
            selection[origin] = next?.id
            if let next, origin == currentSpaceID { wake(next) }
        }
        scheduleSave()
    }

    func selectTab(number: Int) {
        let tabs = visibleTabs
        // ⌘9 vai para a última, como nos outros navegadores.
        if number == 9, let last = tabs.last {
            select(last)
        } else if tabs.indices.contains(number - 1) {
            select(tabs[number - 1])
        }
    }

    func cycleTab(by step: Int) {
        let tabs = visibleTabs
        guard !tabs.isEmpty else { return }
        let current = tabs.firstIndex { $0.id == selectedTab?.id } ?? 0
        select(tabs[(current + step + tabs.count) % tabs.count])
    }

    /// ⌃Tab: cada toque avança na lista; soltar o ⌃ abre a aba destacada.
    func stepSwitcher(by step: Int) {
        if switcher == nil {
            let current = selectedTab.map { [$0] } ?? []
            let others = visibleTabs.filter { $0.id != selectedTab?.id }.sorted { $0.lastActive > $1.lastActive }
            switcher = Switcher(tabs: Array((current + others).prefix(5)))
            switcher?.tabs.forEach { $0.refreshPreview() }
        }
        guard let state = switcher, state.tabs.count > 1 else { return switcher = nil }
        switcher?.index = (state.index + step + state.tabs.count) % state.tabs.count
    }

    func commitSwitcher() {
        guard let state = switcher else { return }
        switcher = nil
        select(state.tabs[state.index])
    }

    // MARK: Busca na página

    func find(in tab: Tab, backwards: Bool = false) {
        guard let webView = tab.webView, !findText.isEmpty else { return }
        let options = WKFindConfiguration()
        options.backwards = backwards
        options.wraps = true
        webView.find(findText, configuration: options) { [weak self] result in
            self?.findFailed = !result.matchFound
        }
    }

    // MARK: Janela rápida

    /// Usa os logins do perfil da aba de origem ou, sem ela, do perfil atual. Sem endereço, abre pedindo um.
    func openLittleWindow(_ url: URL? = nil, from origin: Tab? = nil) {
        let tab = Tab(url: url)
        present(tab, like: origin)
        if url != nil { wake(tab) }
    }

    private func present(_ tab: Tab, like origin: Tab?) {
        let spaceID = origin.flatMap { space(of: $0)?.id } ?? currentSpaceID
        tab.owner = self
        // Com o estado da principal, que não acaba se a janela de origem fechar.
        let little = LittleWindow(tab: tab, spaceID: spaceID, store: main)
        shared.littleWindows.append(little)
        little.window.makeKeyAndOrderFront(nil)
    }

    /// Vira uma aba do perfil, na janela de onde ela saiu. Se os logins forem os mesmos, a página continua como está.
    func move(_ little: LittleWindow, to spaceID: UUID) {
        if let owner = little.tab.owner, owner !== self { return owner.move(little, to: spaceID) }
        guard let origin = space(of: little.tab),
              let target = shared.spaces.firstIndex(where: { $0.id == spaceID }),
              shared.spaces[target].isPrivate == origin.isPrivate else { return }
        shared.littleWindows.removeAll { $0 === little }
        little.window.close()
        if dataStore(for: origin) !== dataStore(for: shared.spaces[target]) { little.tab.suspend() }
        little.tab.owner = self
        shared.spaces[target].tabs.append(little.tab)
        commandMode = nil
        select(little.tab)
        showWindow()
    }

    func littleWindowDidClose(_ little: LittleWindow) {
        // Já fora da lista: a página foi para um perfil e continua viva.
        guard littleWindows.contains(where: { $0 === little }) else { return }
        if little.isRemembered, let space = space(of: little.tab) { rememberClosed(little.tab, in: space) }
        shared.littleWindows.removeAll { $0 === little }
        little.tab.discard()
    }

    // MARK: Perfis

    func addSpace(name: String, isPrivate: Bool = false) {
        let used = Set(shared.spaces.map { $0.color })
        let color = ProfileColor.allCases.first { !used.contains($0) } ?? .teal
        let space = Space(
            name: name,
            color: isPrivate ? .graphite : color,
            symbol: isPrivate ? "eyeglasses" : Space.symbols[shared.spaces.count % Space.symbols.count],
            hasOwnLogins: !isPrivate,
            isPrivate: isPrivate
        )
        shared.spaces.append(space)
        selectSpace(space.id)
        commandMode = .newTab
    }

    func openPrivateSpace() {
        if let existing = shared.spaces.first(where: { $0.isPrivate }) {
            selectSpace(existing.id)
            commandMode = .newTab
        } else {
            addSpace(name: "Anônimo", isPrivate: true)
        }
    }

    func selectSpace(_ id: UUID) {
        guard let target = shared.spaces.firstIndex(where: { $0.id == id }) else { return }
        movedForward = target >= currentIndex
        selectedTab?.lastActive = Date()
        isFinding = false
        currentSpaceID = id
        wakeShown()
        scheduleSave()
    }

    func selectSpace(number: Int) {
        if shared.spaces.indices.contains(number - 1) { selectSpace(shared.spaces[number - 1].id) }
    }

    func cycleSpace(by step: Int) {
        let spaces = shared.spaces
        guard spaces.count > 1 else { return }
        selectSpace(spaces[(currentIndex + step + spaces.count) % spaces.count].id)
    }

    func updateSpace(_ id: UUID, _ change: (inout Space) -> Void) {
        guard let index = shared.spaces.firstIndex(where: { $0.id == id }) else { return }
        change(&shared.spaces[index])
        scheduleSave()
    }

    /// Liga ou desliga os logins próprios. As páginas abertas são recarregadas com os novos cookies.
    func setOwnLogins(_ isOn: Bool, for id: UUID) {
        guard let index = shared.spaces.firstIndex(where: { $0.id == id }),
              !shared.spaces[index].isPrivate, shared.spaces[index].hasOwnLogins != isOn else { return }
        let little = littleWindows.filter { $0.spaceID == id }.map { $0.tab }
        (shared.spaces[index].tabs + little).forEach { $0.suspend() }
        shared.spaces[index].hasOwnLogins = isOn
        little.filter { $0.url != nil }.forEach { wake($0) }
        for window in shared.windows where window.currentSpaceID == id { window.wakeShown() }
        scheduleSave()
    }

    private func dataStore(for space: Space) -> WKWebsiteDataStore {
        if space.isPrivate { return shared.privateDataStore }
        guard space.hasOwnLogins else { return .default() }
        if let existing = shared.dataStores[space.id] { return existing }
        let store = WKWebsiteDataStore(forIdentifier: space.id)
        shared.dataStores[space.id] = store
        return store
    }

    /// Perfis com logins próprios também têm histórico próprio. Anônimo não tem nenhum.
    private func history(for space: Space) -> History? {
        guard !space.isPrivate else { return nil }
        let file = space.hasOwnLogins ? "history-\(space.id.uuidString).json" : "history.json"
        if let existing = shared.histories[file] { return existing }
        let history = History(file: file)
        shared.histories[file] = history
        return history
    }

    func record(_ url: URL, title: String, for tab: Tab) {
        guard let space = space(of: tab) else { return }
        history(for: space)?.record(url: url, title: title)
    }

    /// Sites de página única trocam de endereço sem recarregar; espera o título assentar.
    private func recordInPageNavigation(_ tab: Tab) {
        guard let url = tab.url else { return }
        Task { [weak self, weak tab] in
            try? await Task.sleep(nanoseconds: 1_000_000_000)
            guard let self, let tab, tab.url == url, !tab.isLoading else { return }
            self.record(url, title: tab.title, for: tab)
            self.scheduleSave()
        }
    }

    func closePrivateSpace() {
        if let space = shared.spaces.first(where: { $0.isPrivate }) { deleteSpace(space.id) }
    }

    func deleteSpace(_ id: UUID) {
        guard shared.spaces.count > 1, let index = shared.spaces.firstIndex(where: { $0.id == id }) else { return }
        let space = shared.spaces[index]
        let neighborID = shared.spaces[index == 0 ? 1 : index - 1].id
        for little in littleWindows where little.spaceID == id { close(little.tab, remember: false) }
        for window in shared.windows {
            if window.currentSpaceID == id { window.selectSpace(neighborID) }
            window.selection[id] = nil
        }
        shared.spaces.removeAll { $0.id == id }
        space.tabs.forEach { $0.discard() }
        if space.isPrivate {
            // Descarta cookies e cache da navegação anônima.
            shared.privateDataStore = WKWebsiteDataStore.nonPersistent()
            downloads.forgetPrivate()
            blocker.forgetPrivate()
        } else {
            eraseOwnData(of: space)
        }
        scheduleSave()
        shared.windows.forEach { $0.closeIfEmpty() }
    }

    /// Apaga histórico, cookies e cache próprios do perfil. Mesmo com os logins próprios
    /// desligados agora, pode haver dados de quando estavam ligados.
    private func eraseOwnData(of space: Space) {
        var own = space
        own.hasOwnLogins = true
        if let history = self.history(for: own) {
            history.deleteFile()
            // Fora da lista, para não voltar como arquivo vazio ao sair do Brisa.
            shared.histories = shared.histories.filter { $0.value !== history }
        }
        dataStore(for: own).removeData(
            ofTypes: WKWebsiteDataStore.allWebsiteDataTypes(),
            modifiedSince: .distantPast
        ) {}
    }

    // MARK: Endereço e sugestões

    func submit(_ input: String) {
        let mode = commandMode
        dismissCommand()
        guard let url = AddressParser.url(from: input) else { return }
        open(url, inNewTab: mode != .editAddress)
    }

    func choose(_ suggestion: Suggestion) {
        let mode = commandMode
        dismissCommand()
        switch suggestion {
        case .tab(let tab):
            select(tab)
        case .history(let entry):
            if let url = URL(string: entry.url) { open(url, inNewTab: mode != .editAddress) }
        }
    }

    private func open(_ url: URL, inNewTab: Bool) {
        if !inNewTab, let tab = selectedTab { load(url, in: tab) } else { newTab(url) }
    }

    func load(_ url: URL, in tab: Tab) {
        // Página de extensão precisa de uma WebView com a configuração da extensão.
        if url.scheme == "webkit-extension" { tab.discard() }
        wake(tab, restoring: false)
        tab.load(url)
    }

    func dismissCommand() {
        commandMode = nil
        focusPage()
    }

    func focusPage() {
        guard let webView = selectedTab?.webView else { return }
        webView.window?.makeFirstResponder(webView)
    }

    func suggestions(for text: String, mode: CommandMode, owner: Tab? = nil) -> [Suggestion] {
        let query = text.trimmingCharacters(in: .whitespaces).lowercased()
        guard let space = owner.flatMap({ space(of: $0) }) ?? currentSpace else { return [] }
        let current = owner ?? selectedTab
        if mode == .history {
            let found = query.isEmpty ? history(for: space)?.recent(limit: 10)
                : history(for: space)?.search(query, limit: 10)
            return (found ?? []).map { .history($0) }
        }
        guard !query.isEmpty else { return [] }
        // Abas anônimas só aparecem nas sugestões do próprio perfil anônimo.
        let candidates = shared.spaces.filter { !$0.isPrivate || $0.id == space.id }.flatMap { $0.tabs }
        let tabs = candidates.filter { tab in
            tab.id != current?.id
                && (tab.title.lowercased().contains(query)
                    || (tab.url?.absoluteString.lowercased().contains(query) ?? false))
        }
        return tabs.prefix(3).map { Suggestion.tab($0) }
            + (history(for: space)?.search(query, limit: 5) ?? []).map { Suggestion.history($0) }
    }

    // MARK: WebViews

    private func wakeShown() {
        if let tab = selectedTab { wake(tab) }
        if let partner = splitPartner { wake(partner) }
    }

    private func wake(_ tab: Tab, restoring: Bool = true) {
        tab.lastActive = Date()
        guard tab.webView == nil, let space = space(of: tab) else { return }
        tab.onInPageNavigation = { $0.owner?.recordInPageNavigation($0) }
        tab.attach(makeWebView(dataStore: dataStore(for: space), isPrivate: space.isPrivate, url: tab.url))
        if restoring { tab.restore() }
    }

    private func makeWebView(dataStore: WKWebsiteDataStore, isPrivate: Bool, url: URL?) -> WKWebView {
        // A configuração de uma página da extensão já vem pronta e é dividida entre as páginas dela:
        // o aviso de rascunho, registrado de novo, derrubaria o app.
        if let page = extensionPage(url, isPrivate: isPrivate) {
            return prepare(WKWebView(frame: .zero, configuration: page))
        }
        let config = WKWebViewConfiguration()
        config.websiteDataStore = dataStore
        // No anônimo, as extensões não veem nada.
        if #available(macOS 15.4, *), !isPrivate { config.webExtensionController = extensions.controller }
        config.applicationNameForUserAgent = Self.userAgentSuffix
        config.mediaTypesRequiringUserActionForPlayback = .audio
        config.preferences.isElementFullscreenEnabled = true
        config.preferences.javaScriptCanOpenWindowsAutomatically = false
        // Habilita "Inspecionar elemento" no clique direito.
        config.preferences.setValue(true, forKey: "developerExtrasEnabled")
        config.userContentController.addUserScript(Drafts.script)
        config.userContentController.add(shared.webDelegate, contentWorld: Drafts.world, name: Drafts.handlerName)
        blocker.apply(to: config.userContentController, host: nil, isPrivate: false)
        return prepare(WKWebView(frame: .zero, configuration: config))
    }

    /// Opções e outras páginas da própria extensão abertas em aba.
    private func extensionPage(_ url: URL?, isPrivate: Bool) -> WKWebViewConfiguration? {
        guard #available(macOS 15.4, *), !isPrivate, let url else { return nil }
        return extensions.controller.extensionContext(for: url)?.webViewConfiguration
    }

    private func prepare(_ webView: WKWebView) -> WKWebView {
        webView.navigationDelegate = shared.webDelegate
        webView.uiDelegate = shared.webDelegate
        webView.allowsBackForwardNavigationGestures = true
        webView.allowsMagnification = true
        return webView
    }

    /// Sem este sufixo, muitos sites tratam a WKWebView como navegador desconhecido.
    private static let userAgentSuffix: String = {
        let safari = Bundle(path: "/Applications/Safari.app")
        let version = safari?.infoDictionary?["CFBundleShortVersionString"] as? String ?? "17.0"
        return "Version/\(version) Safari/605.1.15"
    }()

    /// window.open(): o WebKit exige que a nova WebView use a configuração recebida.
    func openPopup(configuration: WKWebViewConfiguration, from opener: WKWebView) -> WKWebView? {
        guard let parent = self.tab(for: opener) else { return nil }
        let tab = Tab(url: nil)
        tab.opener = parent
        tab.onInPageNavigation = { $0.owner?.recordInPageNavigation($0) }
        tab.attach(prepare(WKWebView(frame: opener.bounds, configuration: configuration)))
        if littleWindow(of: parent) != nil {
            present(tab, like: parent)
            return tab.webView
        }
        insert(tab, after: parent)
        if parent.id == selectedTab?.id { select(tab) }
        return tab.webView
    }

    func toggleBlocker() {
        shared.objectWillChange.send()
        blocker.isEnabled.toggle()
        applyBlocker()
        selectedTab?.reload()
        Task { if await blocker.updateIfNeeded() { applyBlocker() } }
    }

    /// Liga ou desliga o bloqueador só no site da aba.
    func toggleBlocker(for tab: Tab) {
        guard let host = tab.url?.host else { return }
        shared.objectWillChange.send()
        blocker.toggleAllowed(host, isPrivate: isPrivate(tab))
        applyBlocker()
        tab.reload()
    }

    private func applyBlocker() {
        for tab in allTabs {
            guard let webView = tab.webView else { continue }
            blocker.apply(to: webView.configuration.userContentController, host: tab.url?.host,
                          isPrivate: isPrivate(tab))
        }
    }

    // MARK: Suspensão

    func suspendIdleTabs() {
        let minutes = prefs.suspendMinutes
        guard minutes > 0 else { return }
        let deadline = Date().addingTimeInterval(-Double(minutes) * 60)
        for tab in allTabs where tab.lastActive < deadline { suspendIfSafe(tab) }
    }

    func suspendAllBackgroundTabs() {
        for tab in allTabs { suspendIfSafe(tab) }
    }

    /// Não suspende a aba visível, nem as que tocam mídia, usam câmera/microfone,
    /// têm formulário preenchido ou aguardam um pop-up de login.
    private func suspendIfSafe(_ tab: Tab) {
        guard let webView = tab.webView, !isShowing(tab), littleWindow(of: tab) == nil,
              webView.cameraCaptureState == .none, webView.microphoneCaptureState == .none,
              !allTabs.contains(where: { $0.opener === tab && $0.webView != nil }) else { return }

        webView.requestMediaPlaybackState { [weak self, weak tab] state in
            guard state != .playing else { return }
            Task { @MainActor in
                guard let self, let tab, await !self.hasDraft(tab),
                      tab.webView === webView, !self.isShowing(tab) else { return }
                tab.suspend()
            }
        }
    }

    private func hasDraft(_ tab: Tab) async -> Bool {
        guard let webView = tab.webView else { return false }
        for frame in tab.draftFrames {
            // Na dúvida (o quadro não respondeu), mantém a aba.
            let result = try? await webView.evaluateJavaScript(Drafts.check, in: frame, contentWorld: Drafts.world)
            if (result as? Bool) != false { return true }
        }
        return false
    }

    // MARK: Importação

    /// Os links entram no perfil com esse nome, criado se preciso. Os que ele já tem
    /// são ignorados, então repetir a importação não duplica nada.
    func importLinks(_ links: [URL], into name: String) {
        let index: Int
        if let existing = shared.spaces.firstIndex(where: { $0.name == name && !$0.isPrivate }) {
            index = existing
        } else {
            let colors = ProfileColor.allCases
            let used = Set(shared.spaces.map { $0.color })
            shared.spaces.append(Space(
                name: name,
                color: colors.first { !used.contains($0) } ?? colors[shared.spaces.count % colors.count],
                symbol: Space.symbols[shared.spaces.count % Space.symbols.count]
            ))
            index = shared.spaces.count - 1
        }
        let known = Set(shared.spaces[index].tabs.flatMap { [$0.url, $0.homeURL] }.compactMap { $0 })
        let tabs = links.filter { !known.contains($0) }.map { Tab(url: $0) }
        tabs.forEach { $0.owner = self }
        shared.spaces[index].tabs += tabs
        let id = shared.spaces[index].id
        selectSpace(id)
        commandMode = nil
        // Remove o perfil inicial se ele ainda estiver vazio.
        shared.spaces.removeAll { $0.tabs.isEmpty && !$0.isPrivate && $0.name == "Pessoal" && $0.id != id }
        for window in shared.windows where window.currentSpace == nil { window.selectSpace(id) }
        scheduleSave()
    }

    // MARK: Sessão

    /// Limpa o perfil atual (e os que dividem os mesmos logins com ele).
    func clearBrowsingData() {
        guard let space = currentSpace else { return }
        history(for: space)?.clear()
        shared.closedTabs.removeAll()
        if !space.isPrivate, !space.hasOwnLogins {
            shared.spaces.filter { !$0.isPrivate && !$0.hasOwnLogins }.forEach { eraseOwnData(of: $0) }
        }
        dataStore(for: space).removeData(
            ofTypes: WKWebsiteDataStore.allWebsiteDataTypes(),
            modifiedSince: .distantPast
        ) { [weak self] in
            self?.selectedTab?.reload()
        }
    }

    /// Com um prazo escolhido nos Ajustes, apaga as páginas vencidas de todos os perfis.
    func expireHistory() {
        guard prefs.historyDays > 0 else { return }
        shared.spaces.forEach { history(for: $0)?.expire() }
    }

    func saveHistory() {
        shared.histories.values.forEach { $0.saveNow() }
    }

    /// Lista de perfis e abas em Markdown, para guardar ou levar a outro navegador.
    func exportMarkdown() -> String {
        shared.spaces.filter { !$0.isPrivate }.map { space in
            let lines = space.tabs.compactMap { tab -> String? in
                guard tab.url != nil else { return nil }
                return "- \(tab.isPinned ? "📌 " : "")\(tab.markdownLink)"
            }
            return "## \(space.name)\n\n" + lines.joined(separator: "\n")
        }.joined(separator: "\n\n") + "\n"
    }

    func scheduleSave() {
        shared.saveTask?.cancel()
        shared.saveTask = Task { [weak self] in
            try? await Task.sleep(nanoseconds: 1_000_000_000)
            guard !Task.isCancelled else { return }
            self?.saveSession()
        }
    }

    func saveSession() {
        shared.saveTask?.cancel()
        let regular = shared.spaces.filter { !$0.isPrivate }
        let saved = regular.map { space in
            // A escolha que fica é a da principal; em um perfil sem abas nela, a de outra janela.
            let selected = shared.windows.compactMap { $0.selection[space.id] }.first
            return SavedSpace(
                id: space.id,
                color: space.color,
                symbol: space.symbol,
                hasOwnLogins: space.hasOwnLogins,
                name: space.name,
                tabs: space.tabs.map {
                    SavedTab(url: $0.url?.absoluteString, title: $0.title, isPinned: $0.isPinned,
                             homeURL: $0.homeURL?.absoluteString, icon: $0.favicon?.data)
                },
                selectedIndex: space.tabs.firstIndex { $0.id == selected },
                splits: space.splits.compactMap { pair in
                    guard let left = space.tabs.firstIndex(where: { $0.id == pair.left }),
                          let right = space.tabs.firstIndex(where: { $0.id == pair.right }) else { return nil }
                    return [left, right]
                }
            )
        }
        let index = regular.firstIndex { $0.id == main.currentSpaceID } ?? 0
        Storage.save(SavedSession(spaces: saved, currentIndex: index), to: "session.json")
    }
}
