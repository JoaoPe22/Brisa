import SwiftUI
import UniformTypeIdentifiers

/// Ícone do site, ou a inicial do endereço enquanto não há ícone.
@MainActor
struct TabIcon: View {
    @ObservedObject var tab: Tab
    var size: CGFloat = 16

    var body: some View {
        if let favicon = tab.favicon {
            Image(nsImage: favicon.image).resizable().frame(width: size, height: size)
        } else {
            let name = tab.url?.host?.replacingOccurrences(of: "www.", with: "") ?? tab.title
            Text(name.prefix(1).uppercased())
                .font(.system(size: size * 0.6, weight: .bold))
                .foregroundStyle(.secondary)
                .frame(width: size, height: size)
                .background(RoundedRectangle(cornerRadius: 4).fill(Color.primary.opacity(0.1)))
        }
    }
}

/// Linha da lista: uma aba, ou as duas de uma tela dividida lado a lado.
@MainActor
struct TabGroupView: View {
    @EnvironmentObject private var store: BrowserStore
    let group: TabRowGroup
    let selectedID: UUID?
    let namespace: Namespace.ID

    var body: some View {
        if group.tabs.count == 1 {
            // O par está em outra seção (uma das abas é fixada): o ícone mostra a divisão.
            TabRow(tab: group.tabs[0], isSelected: group.id == selectedID, namespace: namespace,
                   showsSplitBadge: store.partner(of: group.tabs[0]) != nil)
        } else {
            let hasSelection = group.tabs.contains { $0.id == selectedID }
            let color = store.currentSpace?.color.color ?? .accentColor
            HStack(spacing: 0) {
                TabRow(tab: group.tabs[0], isSelected: group.tabs[0].id == selectedID, namespace: namespace)
                Rectangle().fill(Color.primary.opacity(0.18)).frame(width: 1, height: 16)
                TabRow(tab: group.tabs[1], isSelected: group.tabs[1].id == selectedID, namespace: namespace)
            }
            .padding(2)
            .background(RoundedRectangle(cornerRadius: 14).fill(color.opacity(hasSelection ? 0.14 : 0.07)))
            .overlay(RoundedRectangle(cornerRadius: 14)
                .strokeBorder(color.opacity(hasSelection ? 0.7 : 0.3), lineWidth: 1))
            .accessibilityElement(children: .contain)
            .accessibilityLabel("Tela dividida")
        }
    }
}

/// Fundo da aba: o destaque da selecionada desliza de uma para outra.
@MainActor
struct TabBackground: View {
    let isSelected: Bool
    let isHovering: Bool
    let namespace: Namespace.ID

    var body: some View {
        ZStack {
            if isSelected {
                RoundedRectangle(cornerRadius: 12)
                    .fill(Color(nsColor: .controlColor).opacity(0.6))
                    .glass(in: RoundedRectangle(cornerRadius: 12))
                    .matchedGeometryEffect(id: "selection", in: namespace)
            } else if isHovering {
                RoundedRectangle(cornerRadius: 12).fill(Color.primary.opacity(0.07))
            }
        }
    }
}

/// Menu do clique direito, igual em todos os formatos de aba.
@MainActor
struct TabActions: View {
    let store: BrowserStore
    let tab: Tab

    var body: some View {
        Button(tab.isPinned ? "Desafixar" : "Fixar") { store.togglePin(tab) }
        if tab.isPinned, let home = tab.homeURL, home != tab.url {
            Button("Voltar ao endereço fixado") { store.returnHome(tab) }
            Button("Fixar no endereço atual") { store.updateHome(tab) }
        }
        Button("Duplicar") {
            if let url = tab.url { store.newTab(url, after: tab) }
        }
        if store.partner(of: tab) != nil {
            Button("Desfazer divisão") { store.unsplit(tab) }
        } else if let selected = store.selectedTab, selected.id != tab.id {
            Button("Dividir tela com a aba atual") { store.split(selected, with: tab) }
        }
        Button("Copiar endereço") {
            guard let url = tab.url else { return }
            NSPasteboard.general.clearContents()
            NSPasteboard.general.setString(url.absoluteString, forType: .string)
        }
        let targets = store.spaces.filter { $0.id != store.currentSpaceID && !$0.isPrivate }
        if !targets.isEmpty, !store.isPrivate(tab) {
            Menu("Mover para o perfil") {
                ForEach(targets) { space in
                    Button(space.name) { store.move(tab, to: space.id) }
                }
            }
        }
        Divider()
        Button(tab.isPinned ? "Descarregar" : "Fechar") { store.close(tab) }
    }
}

/// Abas recentes, mostradas enquanto ⌃ estiver pressionado (⌃Tab).
@MainActor
struct TabSwitcher: View {
    let switcher: BrowserStore.Switcher

    var body: some View {
        HStack(spacing: 8) {
            ForEach(Array(switcher.tabs.enumerated()), id: \.element.id) { index, tab in
                SwitcherCard(tab: tab, isHighlighted: index == switcher.index)
            }
        }
        .padding(10)
        .glass(in: RoundedRectangle(cornerRadius: 24))
        .padding(24)
    }
}

/// Prévia da página, ou o ícone enquanto a aba nunca foi vista.
@MainActor
private struct SwitcherCard: View {
    @ObservedObject var tab: Tab
    let isHighlighted: Bool

    var body: some View {
        VStack(spacing: 8) {
            ZStack {
                RoundedRectangle(cornerRadius: 8).fill(Color.primary.opacity(0.06))
                if let preview = tab.preview {
                    Image(nsImage: preview)
                        .resizable()
                        .aspectRatio(contentMode: .fill)
                        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
                        .clipped()
                } else {
                    TabIcon(tab: tab, size: 32)
                }
            }
            .frame(height: 100)
            .clipShape(RoundedRectangle(cornerRadius: 8))
            HStack(spacing: 6) {
                TabIcon(tab: tab, size: 14)
                Text(tab.title).font(.system(size: 11)).lineLimit(1)
            }
        }
        .padding(8)
        .frame(minWidth: 90, maxWidth: 170)
        .background(RoundedRectangle(cornerRadius: 14)
            .fill(Color.primary.opacity(isHighlighted ? 0.14 : 0)))
    }
}

/// O SwiftUI não tem gesto para o botão do meio. Esta camada só existe para ele;
/// os outros cliques, o arrasto e o menu passam direto para a aba.
@MainActor
private struct MiddleClick: NSViewRepresentable {
    let action: () -> Void

    final class ClickView: NSView {
        var action: () -> Void = {}

        override func hitTest(_ point: NSPoint) -> NSView? {
            guard let event = NSApp.currentEvent, event.type == .otherMouseDown || event.type == .otherMouseUp,
                  event.buttonNumber == 2 else { return nil }
            return super.hitTest(point)
        }

        override func otherMouseDown(with event: NSEvent) {}

        /// Soltar fora da aba cancela, como em qualquer botão.
        override func otherMouseUp(with event: NSEvent) {
            if bounds.contains(convert(event.locationInWindow, from: nil)) { action() }
        }
    }

    func makeNSView(context: Context) -> ClickView { ClickView() }
    func updateNSView(_ view: ClickView, context: Context) { view.action = action }
}

/// Comportamento comum: clique, menu, arrastar para reordenar, fixar ou levar a outra janela.
@MainActor
private struct TabBehavior: ViewModifier {
    @EnvironmentObject private var store: BrowserStore
    @ObservedObject var tab: Tab
    let isSelected: Bool
    @State private var dropZone: TabDropZone?
    @State private var area = DropArea()

    func body(content: Content) -> some View {
        content
            // Abas suspensas ficam mais claras.
            .opacity(tab.webView == nil ? 0.6 : 1)
            .contentShape(Rectangle())
            .onTapGesture { store.select(tab) }
            .overlay(MiddleClick { store.close(tab) })
            .help(tab.title)
            .accessibilityElement(children: .combine)
            .accessibilityLabel(tab.title)
            .accessibilityAddTraits(isSelected ? [.isButton, .isSelected] : .isButton)
            .contextMenu { TabActions(store: store, tab: tab) }
            .onDrag { TabDrag.shared.begin(tab) }
            .background(GeometryReader { geometry in
                Color.clear
                    .onAppear { area.size = geometry.size }
                    .onChange(of: geometry.size) { _, newSize in area.size = newSize }
            })
            .overlay { dropIndicator }
            .onDrop(of: [TabDrag.type], delegate: TabDrop(store: store, target: tab, area: area,
                                                           isHorizontal: isHorizontal, zone: $dropZone))
    }

    /// Abas lado a lado (no topo ou fixadas em grade) reordenam pela esquerda; em lista, por cima.
    private var isHorizontal: Bool {
        store.prefs.tabLayout == .top || (tab.isPinned && store.prefs.pinnedGrid)
    }

    @ViewBuilder
    private var dropIndicator: some View {
        switch dropZone {
        case .split:
            RoundedRectangle(cornerRadius: 12)
                .strokeBorder(Color.accentColor, lineWidth: 2)
                .overlay(alignment: .trailing) {
                    Image(systemName: "rectangle.split.2x1.fill")
                        .font(.system(size: 11))
                        .foregroundStyle(Color.accentColor)
                        .padding(.trailing, 8)
                }
                .allowsHitTesting(false)
        case .before, .after:
            let isAfter = dropZone == .after
            ZStack(alignment: isHorizontal ? (isAfter ? .trailing : .leading) : (isAfter ? .bottom : .top)) {
                Color.clear
                Capsule()
                    .fill(Color.accentColor)
                    .frame(width: isHorizontal ? 2 : nil, height: isHorizontal ? nil : 2)
            }
            .allowsHitTesting(false)
        case nil:
            EmptyView()
        }
    }
}

/// Onde a aba arrastada vai cair: no começo da outra muda a ordem; no resto, divide a tela.
/// Uma que vem da outra seção, ou de outra janela, só entra na lista, antes ou depois.
enum TabDropZone { case split, before, after }

/// Tamanho da aba para o arrasto. É uma classe para que guardá-lo não redesenhe a lista
/// a cada quadro das animações.
@MainActor
final class DropArea {
    var size: CGSize = .zero
}

@MainActor
private struct TabDrop: DropDelegate {
    let store: BrowserStore
    let target: Tab
    let area: DropArea
    let isHorizontal: Bool
    @Binding var zone: TabDropZone?

    func validateDrop(info: DropInfo) -> Bool { TabDrag.shared.tab.map { store.canTake($0) } ?? false }

    func dropUpdated(info: DropInfo) -> DropProposal? {
        // Só redesenha quando a zona muda, não a cada movimento do mouse.
        let next = dropZone(at: info.location)
        if zone != next { zone = next }
        return DropProposal(operation: .move)
    }

    func dropExited(info: DropInfo) { zone = nil }

    func performDrop(info: DropInfo) -> Bool {
        let place = dropZone(at: info.location)
        zone = nil
        guard let dragged = TabDrag.shared.drop() else { return false }
        let store = self.store, target = self.target
        // A lista é refeita: espera o arrasto terminar.
        if let place { Task { @MainActor in store.dropTab(dragged, on: target, at: place) } }
        return true
    }

    /// O começo da aba (em cima, ou à esquerda) põe a arrastada antes dela; o resto divide a tela.
    /// Entre seções ou janelas, não há divisão: arrastar para as fixadas fixa, e para fora delas desafixa.
    private func dropZone(at point: CGPoint) -> TabDropZone? {
        guard let dragged = TabDrag.shared.tab, dragged !== target else { return nil }
        let size = area.size
        let position = isHorizontal ? point.x / max(size.width, 1) : point.y / max(size.height, 1)
        if dragged.isPinned != target.isPinned || dragged.owner !== store { return position < 0.5 ? .before : .after }
        return position < 0.35 ? .before : .split
    }
}

/// Aba em linha, usada na lateral e no topo.
@MainActor
struct TabRow: View {
    @EnvironmentObject private var store: BrowserStore
    @ObservedObject var tab: Tab
    let isSelected: Bool
    let namespace: Namespace.ID
    var showsSplitBadge = false
    @State private var isHovering = false

    var body: some View {
        HStack(spacing: 8) {
            TabIcon(tab: tab)
            Text(tab.title).font(.system(size: 12)).lineLimit(1)
            Spacer(minLength: 0)
            if showsSplitBadge && !isHovering {
                Image(systemName: "rectangle.split.2x1.fill")
                    .font(.system(size: 9))
                    .foregroundStyle(store.currentSpace?.color.color ?? .accentColor)
                    .help("Tela dividida")
            }
            if isHovering {
                Button { store.close(tab) } label: {
                    Image(systemName: tab.isPinned ? "minus" : "xmark")
                        .font(.system(size: 9, weight: .bold))
                        .frame(width: 18, height: 18)
                        .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .help(tab.isPinned ? "Descarregar aba" : "Fechar aba (⌘W)")
            }
        }
        .padding(.horizontal, 9)
        .frame(height: 32)
        .background(TabBackground(isSelected: isSelected, isHovering: isHovering, namespace: namespace))
        .onHover { isHovering = $0 }
        .modifier(TabBehavior(tab: tab, isSelected: isSelected))
    }
}

/// Aba fixada em formato de bloco, só com o ícone.
@MainActor
struct PinnedTile: View {
    @EnvironmentObject private var store: BrowserStore
    @ObservedObject var tab: Tab
    let isSelected: Bool
    let namespace: Namespace.ID
    var height: CGFloat = 44
    @State private var isHovering = false

    var body: some View {
        TabIcon(tab: tab, size: height > 36 ? 20 : 16)
            .frame(maxWidth: .infinity)
            .frame(height: height)
            .background(RoundedRectangle(cornerRadius: 12).fill(Color.primary.opacity(isSelected ? 0 : 0.06)))
            .background(TabBackground(isSelected: isSelected, isHovering: isHovering, namespace: namespace))
            // Na grade, o par não vira uma linha: o ícone mostra que a aba está dividida.
            .overlay(alignment: .topTrailing) {
                if store.partner(of: tab) != nil {
                    Image(systemName: "rectangle.split.2x1.fill")
                        .font(.system(size: 8))
                        .foregroundStyle(store.currentSpace?.color.color ?? .accentColor)
                        .padding(4)
                        .help("Tela dividida")
                }
            }
            .onHover { isHovering = $0 }
            .modifier(TabBehavior(tab: tab, isSelected: isSelected))
    }
}
