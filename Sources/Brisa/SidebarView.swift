import SwiftUI

@MainActor
struct SidebarView: View {
    @EnvironmentObject private var store: BrowserStore
    @EnvironmentObject private var prefs: Preferences
    @ObservedObject var downloads: DownloadManager

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            // Faixa dos botões da janela.
            Color.clear.frame(height: prefs.titleBarHeight)
            ProfileButton()
                .padding(.horizontal, 10)
                .padding(.bottom, 10)
            ZStack {
                if let space = store.currentSpace {
                    TabList(space: space)
                        .id(space.id)
                        .transition(.asymmetric(
                            insertion: .move(edge: store.movedForward ? .trailing : .leading).combined(with: .opacity),
                            removal: .opacity
                        ))
                }
            }
            .clipped()
            if !downloads.items.isEmpty {
                downloadList.transition(.move(edge: .bottom).combined(with: .opacity))
            }
            if store.spaces.count > 1 { profileDots }
        }
        .animation(prefs.motion, value: downloads.items.count)
    }

    /// Troca rápida de perfil. Deslizar com dois dedos na barra faz o mesmo.
    private var profileDots: some View {
        // Com muitos perfis, aperta os ícones; se ainda não couber, a fileira rola.
        ViewThatFits(in: .horizontal) {
            dots(spacing: 8)
            dots(spacing: 4)
            ScrollView(.horizontal) { dots(spacing: 4) }.scrollIndicators(.never)
        }
        .padding(.horizontal, 8)
        .padding(.vertical, 5)
        .glass(in: Capsule())
        .frame(maxWidth: .infinity)
        .padding(.horizontal, 10)
        .padding(.vertical, 10)
    }

    private func dots(spacing: CGFloat) -> some View {
        HStack(spacing: spacing) {
            ForEach(store.spaces) { space in
                let isCurrent = space.id == store.currentSpaceID
                Button { store.selectSpace(space.id) } label: {
                    ProfileBadge(space: space, size: 22)
                        .opacity(isCurrent ? 1 : 0.45)
                        .scaleEffect(isCurrent ? 1 : 0.86)
                        .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .help(space.name)
                .accessibilityLabel(space.name)
            }
        }
    }

    private var downloadList: some View {
        VStack(spacing: 4) {
            Divider()
            ForEach(downloads.items.prefix(4)) { item in
                DownloadRow(item: item, manager: downloads)
            }
        }
        .padding(.bottom, 6)
    }
}

/// Abas de um perfil. Recebe o perfil por valor para que, na troca, a lista que
/// está saindo continue mostrando as próprias abas.
@MainActor
struct TabList: View {
    @EnvironmentObject private var store: BrowserStore
    @EnvironmentObject private var prefs: Preferences
    let space: Space
    @Namespace private var selection

    var body: some View {
        let tabs = space.orderedTabs
        let pinned = tabs.filter { $0.isPinned }
        let others = tabs.filter { !$0.isPinned }
        let selectedID = space.selectedTabID
        return ScrollView {
            VStack(spacing: 3) {
                if !pinned.isEmpty {
                    if prefs.pinnedGrid {
                        LazyVGrid(columns: [GridItem(.adaptive(minimum: 48), spacing: 6)], spacing: 6) {
                            ForEach(pinned) { tab in
                                PinnedTile(tab: tab, isSelected: tab.id == selectedID, namespace: selection)
                            }
                        }
                    } else {
                        ForEach(space.rows(pinned)) { group in
                            TabGroupView(group: group, selectedID: selectedID, namespace: selection)
                        }
                    }
                    Divider().padding(.vertical, 6)
                }
                newTabButton
                LazyVStack(spacing: 3) {
                    ForEach(space.rows(others)) { group in
                        TabGroupView(group: group, selectedID: selectedID, namespace: selection)
                            .transition(.opacity.combined(with: .scale(scale: 0.94)))
                    }
                }
            }
            .padding(.horizontal, 10)
            .padding(.bottom, 8)
            .animation(prefs.motion, value: tabs.map { $0.id })
            .animation(prefs.motion, value: selectedID)
        }
        .scrollIndicators(.never)
        .dropDestination(for: String.self) { items, _ in store.dropTabOutside(items) }
    }

    private var newTabButton: some View {
        Button { store.commandMode = .newTab } label: {
            HStack(spacing: 8) {
                Image(systemName: "plus").frame(width: 16)
                Text("Nova aba")
                Spacer()
            }
            .font(.system(size: 12))
            .foregroundStyle(.secondary)
            .padding(.horizontal, 9)
            .frame(height: 32)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }
}

/// Abas na horizontal, no topo da janela.
@MainActor
struct TopTabBar: View {
    @EnvironmentObject private var store: BrowserStore
    @EnvironmentObject private var prefs: Preferences
    @Namespace private var selection

    var body: some View {
        let tabs = store.visibleTabs
        let rows = store.currentSpace?.rows(tabs) ?? []
        let selectedID = store.selectedTab?.id
        HStack(spacing: 8) {
            ProfileButton(showsName: false)
            ScrollViewReader { scroller in
                ScrollView(.horizontal) {
                    HStack(spacing: 4) {
                        ForEach(rows) { group in
                            Group {
                                if group.tabs.count == 1 {
                                    tabView(group.tabs[0], isSelected: group.id == selectedID)
                                } else {
                                    TabGroupView(group: group, selectedID: selectedID, namespace: selection)
                                        .frame(width: 280)
                                }
                            }
                            .id(group.id)
                            .transition(.opacity.combined(with: .scale(scale: 0.94)))
                        }
                    }
                    .padding(.vertical, 4)
                    .animation(prefs.motion, value: tabs.map { $0.id })
                    .animation(prefs.motion, value: selectedID)
                }
                .scrollIndicators(.never)
                .dropDestination(for: String.self) { items, _ in store.dropTabOutside(items) }
                .onChange(of: selectedID) { _, newID in
                    // Na tela dividida, a linha tem o id da aba da esquerda.
                    if let newID, let row = rows.first(where: { $0.tabs.contains { $0.id == newID } }) {
                        scroller.scrollTo(row.id)
                    }
                }
            }
            Button { store.commandMode = .newTab } label: {
                Image(systemName: "plus").frame(width: 28, height: 28).contentShape(Circle())
            }
            .buttonStyle(.plain)
            .glass(in: Circle(), interactive: true)
            .help("Nova aba (⌘T)")
            .accessibilityLabel("Nova aba")
            DownloadsButton(downloads: store.downloads)
        }
        .padding(.leading, Metrics.windowButtonsWidth)
        .padding(.trailing, 10)
        .frame(height: prefs.titleBarHeight)
    }

    @ViewBuilder
    private func tabView(_ tab: Tab, isSelected: Bool) -> some View {
        if tab.isPinned {
            PinnedTile(tab: tab, isSelected: isSelected, namespace: selection, height: 32)
                .frame(width: 36)
        } else {
            TabRow(tab: tab, isSelected: isSelected, namespace: selection,
                   showsSplitBadge: store.partner(of: tab) != nil)
                .frame(width: 180)
        }
    }
}

/// No layout de topo, os downloads ficam em um botão.
@MainActor
struct DownloadsButton: View {
    @ObservedObject var downloads: DownloadManager
    @State private var isOpen = false

    var body: some View {
        if !downloads.items.isEmpty {
            Button { isOpen.toggle() } label: {
                Image(systemName: downloads.hasRunning ? "arrow.down.circle.fill" : "arrow.down.circle")
                    .frame(width: 28, height: 28)
                    .contentShape(Circle())
            }
            .buttonStyle(.plain)
            .glass(in: Circle(), interactive: true)
            .help("Downloads")
            .accessibilityLabel("Downloads")
            .popover(isPresented: $isOpen, arrowEdge: .bottom) {
                VStack(spacing: 4) {
                    ForEach(downloads.items.prefix(8)) { item in
                        DownloadRow(item: item, manager: downloads)
                    }
                }
                .padding(.vertical, 8)
                .frame(width: 300)
            }
        }
    }
}

@MainActor
struct DownloadRow: View {
    @ObservedObject var item: DownloadItem
    let manager: DownloadManager

    var body: some View {
        HStack(spacing: 8) {
            Image(systemName: symbol).foregroundStyle(.secondary).frame(width: 16)
            VStack(alignment: .leading, spacing: 2) {
                Text(item.filename).font(.system(size: 11)).lineLimit(1).truncationMode(.middle)
                if item.state == .running {
                    ProgressView(value: min(max(item.progress, 0), 1)).controlSize(.small)
                }
            }
            Spacer(minLength: 0)
            Button { manager.remove(item) } label: {
                Image(systemName: "xmark").font(.system(size: 9, weight: .bold))
            }
            .buttonStyle(.plain)
            .help(item.state == .running ? "Cancelar download" : "Tirar da lista")
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 4)
        .contentShape(Rectangle())
        .onTapGesture { manager.reveal(item) }
        .help(helpText)
    }

    private var symbol: String {
        switch item.state {
        case .running: return "arrow.down.circle"
        case .finished: return "checkmark.circle"
        case .failed: return "exclamationmark.triangle"
        }
    }

    private var helpText: String {
        switch item.state {
        case .running: return item.filename
        case .finished: return "Mostrar no Finder"
        case .failed(let reason): return reason
        }
    }
}
