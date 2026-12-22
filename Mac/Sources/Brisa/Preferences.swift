import AppKit
import SwiftUI

/// Escolhas da janela de Ajustes, guardadas em UserDefaults.
@MainActor
final class Preferences: ObservableObject {
    enum TabLayout: String, CaseIterable {
        case sidebar, top

        var name: String { self == .sidebar ? "Na lateral" : "No topo" }
    }

    enum Theme: String, CaseIterable {
        case system, light, dark

        var name: String {
            switch self {
            case .system: return "Automático"
            case .light: return "Claro"
            case .dark: return "Escuro"
            }
        }
    }

    @Published var tabLayout: TabLayout {
        didSet { UserDefaults.standard.set(tabLayout.rawValue, forKey: "tabLayout") }
    }
    @Published var theme: Theme {
        didSet {
            UserDefaults.standard.set(theme.rawValue, forKey: "theme")
            applyTheme()
        }
    }
    @Published var animations: Bool {
        didSet { UserDefaults.standard.set(animations, forKey: "animations") }
    }
    /// Página em um cartão arredondado, com margem em volta.
    @Published var floatingPage: Bool {
        didSet { UserDefaults.standard.set(floatingPage, forKey: "floatingPage") }
    }
    /// Barra com voltar, avançar e endereço (⇧⌘D).
    @Published var showsToolbar: Bool {
        didSet { UserDefaults.standard.set(showsToolbar, forKey: "showsToolbar") }
    }
    @Published var tintWindow: Bool {
        didSet { UserDefaults.standard.set(tintWindow, forKey: "tintWindow") }
    }
    /// Abas fixadas em grade de ícones; desligado, aparecem em lista.
    @Published var pinnedGrid: Bool {
        didSet { UserDefaults.standard.set(pinnedGrid, forKey: "pinnedGrid") }
    }
    /// Minutos até suspender uma aba em segundo plano. 0 = nunca.
    @Published var suspendMinutes: Int {
        didSet { UserDefaults.standard.set(suspendMinutes, forKey: "suspendMinutes") }
    }
    /// Dias que uma página fica no histórico depois da última visita. 0 = sem prazo.
    @Published var historyDays: Int {
        didSet { UserDefaults.standard.set(historyDays, forKey: "historyDays") }
    }
    /// Links clicados em outros apps abrem na janela rápida, como no Arc.
    @Published var linksInLittleWindow: Bool {
        didSet { UserDefaults.standard.set(linksInLittleWindow, forKey: "linksInLittleWindow") }
    }
    @Published var searchEngine: SearchEngine {
        didSet { SearchEngine.current = searchEngine }
    }

    init() {
        let saved = UserDefaults.standard
        // Só quem começa agora ganha o prazo de um ano: quem já usava o Brisa não perde páginas sem escolher.
        // Fica gravado porque o History lê o prazo direto do UserDefaults.
        if saved.object(forKey: "historyDays") == nil {
            let session = Storage.folder.appendingPathComponent("session.json").path
            saved.set(FileManager.default.fileExists(atPath: session) ? 0 : 365, forKey: "historyDays")
        }
        tabLayout = TabLayout(rawValue: saved.string(forKey: "tabLayout") ?? "") ?? .sidebar
        theme = Theme(rawValue: saved.string(forKey: "theme") ?? "") ?? .system
        animations = saved.object(forKey: "animations") as? Bool ?? true
        floatingPage = saved.object(forKey: "floatingPage") as? Bool ?? true
        showsToolbar = saved.object(forKey: "showsToolbar") as? Bool ?? true
        tintWindow = saved.object(forKey: "tintWindow") as? Bool ?? true
        pinnedGrid = saved.object(forKey: "pinnedGrid") as? Bool ?? true
        suspendMinutes = saved.object(forKey: "suspendMinutes") as? Int ?? 10
        historyDays = saved.integer(forKey: "historyDays")
        linksInLittleWindow = saved.object(forKey: "linksInLittleWindow") as? Bool ?? true
        searchEngine = SearchEngine.current
    }

    /// Alturas da barra nativa (.unified e .unifiedCompact): os botões da janela ficam no meio dela.
    var titleBarHeight: CGFloat { floatingPage ? 52 : 40 }
    /// Com a página em cartão, a margem de cima entra na conta do alinhamento.
    var toolbarHeight: CGFloat { floatingPage ? titleBarHeight - 2 * Metrics.pageMargin : titleBarHeight }

    func applyTheme() {
        switch theme {
        case .system: NSApp.appearance = nil
        case .light: NSApp.appearance = NSAppearance(named: .aqua)
        case .dark: NSApp.appearance = NSAppearance(named: .darkAqua)
        }
    }

    /// nil quando a pessoa desligou as animações aqui ou no macOS (Reduzir movimento).
    var motion: Animation? {
        guard animations, !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion else { return nil }
        return .spring(response: 0.28, dampingFraction: 0.86)
    }
}
