import AppKit
import SwiftUI
import UniformTypeIdentifiers

/// Aba sendo arrastada agora, de qualquer janela. O arrasto não sai do Brisa: solta fora dele,
/// a aba ganha uma janela.
@MainActor
final class TabDrag: ObservableObject {
    static let shared = TabDrag()
    /// Um tipo só do Brisa (está no Info.plist): outros apps e as páginas não aceitam a aba como texto.
    static let type = UTType(exportedAs: "br.dev.brisa.navegador.aba")

    @Published private(set) var tab: Tab?
    /// A aba foi solta sem cair em nenhuma lista; definido pelo AppDelegate.
    var onDropOutside: (Tab, NSPoint) -> Void = { _, _ in }

    private var timer: Timer?
    /// Distingue um arrasto do seguinte.
    private var count = 0

    func begin(_ tab: Tab) -> NSItemProvider {
        self.tab = tab
        count += 1
        timer?.invalidate()
        // O SwiftUI não avisa quando nem onde o arrasto termina: acompanha o botão do mouse.
        let ticker = Timer(timeInterval: 1 / 60, repeats: true) { _ in
            MainActor.assumeIsolated { TabDrag.shared.follow() }
        }
        RunLoop.main.add(ticker, forMode: .common)
        timer = ticker

        let id = Data(tab.id.uuidString.utf8)
        let provider = NSItemProvider()
        provider.registerDataRepresentation(forTypeIdentifier: Self.type.identifier, visibility: .all) { done in
            done(id, nil)
            return nil
        }
        return provider
    }

    /// Uma lista recebeu a aba.
    func drop() -> Tab? {
        defer { end() }
        return tab
    }

    /// Mostra a área de fixar? Sim, com uma aba comum no mouse e nenhuma fixada à vista para recebê-la.
    func needsPinZone(in store: BrowserStore, isPinnedHidden: Bool) -> Bool {
        guard isPinnedHidden, let tab else { return false }
        return !tab.isPinned && store.canTake(tab)
    }

    private func end() {
        timer?.invalidate()
        timer = nil
        tab = nil
    }

    private func follow() {
        let escape: CGKeyCode = 53
        if CGEventSource.keyState(.combinedSessionState, key: escape) { return end() }
        guard NSEvent.pressedMouseButtons & 1 == 0 else { return }
        timer?.invalidate()
        timer = nil
        let place = NSEvent.mouseLocation, current = count
        Task { @MainActor in
            // A lista embaixo do mouse, se houver, recebe a aba um instante depois de o botão subir.
            try? await Task.sleep(nanoseconds: 300_000_000)
            guard count == current, let tab else { return }
            end()
            onDropOutside(tab, place)
        }
    }

    /// Janela do Brisa neste ponto, ou nil se ali há outro app ou a mesa.
    static func brisaWindow(at point: NSPoint) -> NSWindow? {
        // O sistema conta a partir do alto da primeira tela; o AppKit, de baixo.
        let spot = CGPoint(x: point.x, y: (NSScreen.screens.first?.frame.maxY ?? 0) - point.y)
        let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID)
        // Da frente para trás. A camada 0 é a das janelas comuns: a imagem do arrasto e o Dock ficam em outras.
        let top = (list as? [[String: Any]] ?? []).first { window in
            guard window[kCGWindowLayer as String] as? Int == 0,
                  window[kCGWindowAlpha as String] as? Double ?? 1 > 0,
                  let bounds = window[kCGWindowBounds as String] as? NSDictionary,
                  let frame = CGRect(dictionaryRepresentation: bounds as CFDictionary) else { return false }
            return frame.contains(spot)
        }
        guard let top, top[kCGWindowOwnerPID as String] as? Int == Int(ProcessInfo.processInfo.processIdentifier),
              let number = top[kCGWindowNumber as String] as? Int else { return nil }
        return NSApp.window(withWindowNumber: number)
    }
}

/// Uma lista, ou parte dela, que recebe abas em qualquer ponto vazio. `isPinned` diz se o ponto é das fixadas.
@MainActor
struct SectionDrop: DropDelegate {
    let store: BrowserStore
    var isTargeted: Binding<Bool>?
    let isPinned: (CGPoint) -> Bool

    init(store: BrowserStore, isTargeted: Binding<Bool>? = nil, isPinned: @escaping (CGPoint) -> Bool) {
        self.store = store
        self.isTargeted = isTargeted
        self.isPinned = isPinned
    }

    func validateDrop(info: DropInfo) -> Bool { TabDrag.shared.tab.map { store.canTake($0) } ?? false }

    func dropEntered(info: DropInfo) { isTargeted?.wrappedValue = true }

    func dropExited(info: DropInfo) { isTargeted?.wrappedValue = false }

    func dropUpdated(info: DropInfo) -> DropProposal? { DropProposal(operation: .move) }

    func performDrop(info: DropInfo) -> Bool {
        let pins = isPinned(info.location)
        guard let dragged = TabDrag.shared.drop() else { return false }
        let store = self.store
        // A lista é refeita: espera o arrasto terminar.
        Task { @MainActor in store.dropTab(dragged, pinned: pins) }
        return true
    }
}

/// Área que aparece durante o arrasto quando não há fixadas à vista.
@MainActor
struct PinZone: View {
    @EnvironmentObject private var store: BrowserStore
    let title: String
    @State private var isTargeted = false

    var body: some View {
        let shape = RoundedRectangle(cornerRadius: 12)
        Label(title, systemImage: "pin")
            .font(.system(size: 12))
            .foregroundStyle(isTargeted ? Color.accentColor : .secondary)
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .background(shape.fill(Color.accentColor.opacity(isTargeted ? 0.15 : 0)))
            .overlay(shape.strokeBorder(isTargeted ? Color.accentColor : Color.primary.opacity(0.25),
                                        style: StrokeStyle(lineWidth: 1, dash: [4, 3])))
            .contentShape(shape)
            .onDrop(of: [TabDrag.type], delegate: SectionDrop(store: store, isTargeted: $isTargeted) { _ in true })
    }
}

/// Quanto a lista rolou. É uma classe para que guardá-lo não redesenhe a lista a cada quadro.
@MainActor
final class ListScroll {
    static let space = "lista"
    var start: CGFloat = 0
    /// As fixadas, que vêm primeiro, já saíram um pouco da tela.
    var hasMoved: Bool { start < -20 }
}

@MainActor
struct ScrollWatcher: View {
    let scroll: ListScroll
    let isHorizontal: Bool

    var body: some View {
        GeometryReader { geometry in
            let frame = geometry.frame(in: .named(ListScroll.space))
            Color.clear.onChange(of: isHorizontal ? frame.minX : frame.minY) { _, start in scroll.start = start }
        }
    }
}
