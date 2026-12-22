import SwiftUI
import WebKit

enum Metrics {
    static let sidebarWidth: CGFloat = 244
    static let windowButtonsWidth: CGFloat = 88
    static let pageMargin: CGFloat = 8
}

@MainActor
struct RootView: View {
    @EnvironmentObject private var store: BrowserStore
    @EnvironmentObject private var prefs: Preferences
    /// Modo foco: abas reveladas enquanto o mouse está sobre elas.
    @State private var isPeeking = false
    /// Tela dividida: quanto da largura fica com a página da esquerda.
    @State private var splitRatio: CGFloat = 0.5

    var body: some View {
        ZStack {
            WindowBackground(space: store.currentSpace, isTinted: prefs.tintWindow)
            if prefs.tabLayout == .sidebar {
                HStack(spacing: 0) {
                    if store.tabsVisible {
                        SidebarView(downloads: store.downloads)
                            .frame(width: Metrics.sidebarWidth)
                            .transition(.move(edge: .leading).combined(with: .opacity))
                    }
                    page
                }
            } else {
                VStack(spacing: 0) {
                    if store.tabsVisible {
                        TopTabBar()
                            .transition(.move(edge: .top).combined(with: .opacity))
                    }
                    page
                }
            }
        }
        .overlay(alignment: .topLeading) {
            if !store.tabsVisible { peekArea }
        }
        .overlay {
            ZStack {
                if let mode = store.commandMode {
                    let address = mode == .editAddress ? store.selectedTab?.url?.absoluteString ?? "" : ""
                    CommandBar(initialText: address, mode: mode, onSubmit: { store.submit($0) },
                               onChoose: { store.choose($0) }, onCancel: { store.dismissCommand() })
                        .id(mode)
                        .transition(.opacity.combined(with: .scale(scale: 0.97)))
                }
                if let switcher = store.switcher { TabSwitcher(switcher: switcher) }
            }
            .animation(prefs.motion, value: store.commandMode)
        }
        .animation(prefs.motion, value: store.tabsVisible)
        .animation(prefs.motion, value: isPeeking)
        .animation(prefs.motion, value: store.currentSpaceID)
        .onChange(of: store.tabsVisible) { isPeeking = false }
        .ignoresSafeArea()
    }

    private var page: some View {
        let isFloating = prefs.floatingPage
        let hasSidebar = prefs.tabLayout == .sidebar && store.tabsVisible
        let hasTopTabs = prefs.tabLayout == .top && store.tabsVisible
        return Group {
            if let tab = store.selectedTab {
                panes(for: tab, hasWindowButtons: !hasSidebar && !hasTopTabs)
            } else {
                EmptyPageView().pageCard()
            }
        }
        .padding(.top, isFloating && !hasTopTabs ? Metrics.pageMargin : 0)
        .padding(.leading, isFloating && !hasSidebar ? Metrics.pageMargin : 0)
        .padding([.trailing, .bottom], isFloating ? Metrics.pageMargin : 0)
    }

    /// Uma página, ou duas lado a lado. Cada aba guarda a mesma view ao entrar e sair da divisão:
    /// assim a página não sai da janela e não precisa ser desenhada de novo.
    private func panes(for tab: Tab, hasWindowButtons: Bool) -> some View {
        var shown = [tab]
        if let partner = store.splitPartner, let pair = store.currentSpace?.pair(of: tab.id) {
            shown = pair.left == tab.id ? [tab, partner] : [partner, tab]
        }
        let isSplit = shown.count == 2
        let leftID = shown[0].id
        return GeometryReader { geometry in
            let gap = Metrics.pageMargin
            HStack(spacing: 0) {
                ForEach(shown) { pane in
                    let isLeft = pane.id == leftID
                    PageView(tab: pane, hasWindowButtons: hasWindowButtons && isLeft,
                             isFocused: pane.id == tab.id, isSplit: isSplit, isLeading: isLeft)
                        .frame(width: isSplit && isLeft ? max(0, (geometry.size.width - gap) * splitRatio) : nil)
                        // Trocar de aba troca a página na hora, sem animar duas páginas ao mesmo tempo.
                        .transition(.identity)
                    if isSplit && isLeft { splitHandle(width: geometry.size.width) }
                }
            }
        }
        .coordinateSpace(name: "panes")
    }

    /// Espaço entre as páginas divididas; arrastar muda a proporção.
    private func splitHandle(width: CGFloat) -> some View {
        Color.clear
            .frame(width: Metrics.pageMargin)
            .contentShape(Rectangle())
            .onHover { if $0 { NSCursor.resizeLeftRight.push() } else { NSCursor.pop() } }
            .gesture(DragGesture(minimumDistance: 1, coordinateSpace: .named("panes")).onChanged { drag in
                splitRatio = min(max(drag.location.x / max(width, 1), 0.2), 0.8)
            })
    }

    @ViewBuilder
    private var peekArea: some View {
        let isSidebar = prefs.tabLayout == .sidebar
        ZStack(alignment: .topLeading) {
            // Faixa fina na borda da janela que revela as abas.
            Color.clear
                .frame(maxWidth: isSidebar ? 7 : .infinity, maxHeight: isSidebar ? .infinity : 7)
                .contentShape(Rectangle())
                .onHover { if $0 { isPeeking = true } }
            if isPeeking {
                Group {
                    if isSidebar {
                        SidebarView(downloads: store.downloads)
                            .frame(width: Metrics.sidebarWidth)
                    } else {
                        TopTabBar()
                    }
                }
                // Quase invisível, mas impede que o clique em um espaço vazio chegue à página.
                .background(Color.black.opacity(0.001))
                .glass(in: RoundedRectangle(cornerRadius: 18))
                .onHover { isInside in
                    if !isInside, !store.showsProfiles { isPeeking = false }
                }
                .transition(.move(edge: isSidebar ? .leading : .top).combined(with: .opacity))
            }
        }
    }
}

/// Fundo translúcido da janela, levemente tingido com a cor do perfil.
@MainActor
struct WindowBackground: View {
    let space: Space?
    let isTinted: Bool

    var body: some View {
        let color = space?.color.color ?? .clear
        let isPrivate = space?.isPrivate == true
        ZStack {
            WindowBlur()
            if isTinted || isPrivate {
                LinearGradient(
                    colors: [color.opacity(isPrivate ? 0.6 : 0.30), color.opacity(isPrivate ? 0.45 : 0.14)],
                    startPoint: .topLeading,
                    endPoint: .bottomTrailing
                )
            }
        }
    }
}

@MainActor
struct EmptyPageView: View {
    @EnvironmentObject private var store: BrowserStore

    var body: some View {
        VStack(spacing: 14) {
            if let space = store.currentSpace {
                ProfileBadge(space: space, size: 52)
                Text(space.name).font(.title2.bold())
                if space.isPrivate {
                    Text("O Brisa não guarda histórico nem cookies daqui. Os sites e a sua rede ainda veem o acesso.")
                        .foregroundStyle(.secondary)
                        .multilineTextAlignment(.center)
                        .frame(maxWidth: 340)
                }
            }
            Button("Nova aba  ⌘T") { store.commandMode = .newTab }
                .controlSize(.large)
                .glassButton(prominent: true)
                .tint(store.currentSpace?.color.color)
        }
    }
}

/// Barra de navegação e página da aba selecionada.
@MainActor
struct PageView: View {
    @EnvironmentObject private var store: BrowserStore
    @EnvironmentObject private var prefs: Preferences
    @ObservedObject var tab: Tab
    let hasWindowButtons: Bool
    /// Na tela dividida, só uma das páginas recebe o teclado.
    var isFocused = true
    var isSplit = false
    /// Só a página da esquerda tem o botão das abas.
    var isLeading = true

    var body: some View {
        VStack(spacing: 0) {
            // Sem as abas, a barra fica: é ela que abre espaço para os botões da janela.
            // Na tela dividida, as duas têm a barra, para as páginas ficarem alinhadas.
            if prefs.showsToolbar || hasWindowButtons || (isSplit && !store.tabsVisible) { toolbar }
            PageContent(tab: tab, takesFocus: isFocused && store.commandMode == nil)
                .overlay(alignment: .top) { ProgressLine(tab: tab, color: store.currentSpace?.color.color) }
                .overlay(alignment: .topTrailing) {
                    if store.isFinding && isFocused {
                        FindBar(tab: tab) {
                            store.isFinding = false
                            store.focusPage()
                        }
                        .transition(.move(edge: .top).combined(with: .opacity))
                    }
                }
                .pageCard()
                .overlay {
                    if isSplit && isFocused {
                        RoundedRectangle(cornerRadius: prefs.floatingPage ? 14 : 0)
                            .strokeBorder(store.currentSpace?.color.color ?? .accentColor, lineWidth: 2)
                            .allowsHitTesting(false)
                    }
                }
        }
        .animation(prefs.motion, value: store.isFinding)
        .animation(prefs.motion, value: prefs.showsToolbar)
    }

    private var toolbar: some View {
        GlassGroup {
            HStack(spacing: 8) {
                if isLeading {
                    IconButton(symbol: prefs.tabLayout == .sidebar ? "sidebar.left" : "rectangle.topthird.inset.filled",
                               help: store.tabsVisible ? "Modo foco (⌘S)" : "Mostrar abas (⌘S)") { store.tabsVisible.toggle() }
                        .glass(in: Circle(), interactive: true)
                }
                NavigationBar(tab: tab) {
                    if !isFocused { store.select(tab) }
                    store.commandMode = .editAddress
                }
            }
        }
        .padding(.trailing, 8)
        .padding(.leading, hasWindowButtons ? Metrics.windowButtonsWidth : 8)
        .frame(height: prefs.toolbarHeight)
    }
}
