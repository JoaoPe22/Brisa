import SwiftUI

enum ProfileColor: String, CaseIterable, Codable {
    case teal, blue, violet, rose, coral, amber, green, graphite

    var color: Color {
        switch self {
        case .teal: return Color(red: 0.10, green: 0.55, blue: 0.54)
        case .blue: return Color(red: 0.20, green: 0.45, blue: 0.82)
        case .violet: return Color(red: 0.47, green: 0.36, blue: 0.78)
        case .rose: return Color(red: 0.78, green: 0.31, blue: 0.51)
        case .coral: return Color(red: 0.83, green: 0.37, blue: 0.28)
        case .amber: return Color(red: 0.72, green: 0.48, blue: 0.10)
        case .green: return Color(red: 0.25, green: 0.55, blue: 0.31)
        case .graphite: return Color(red: 0.36, green: 0.40, blue: 0.45)
        }
    }

    var name: String {
        switch self {
        case .teal: return "Turquesa"
        case .blue: return "Azul"
        case .violet: return "Violeta"
        case .rose: return "Rosa"
        case .coral: return "Coral"
        case .amber: return "Âmbar"
        case .green: return "Verde"
        case .graphite: return "Grafite"
        }
    }
}

/// Um perfil: conjunto de abas com cor, ícone e, se a pessoa quiser, logins próprios.
struct Space: Identifiable {
    static let symbols = [
        "person.fill", "briefcase.fill", "graduationcap.fill", "house.fill",
        "book.fill", "hammer.fill", "heart.fill", "cart.fill",
        "gamecontroller.fill", "airplane", "leaf.fill", "star.fill",
        "globe.americas.fill"
    ]

    /// Também identifica a pasta de cookies do perfil; por isso é salvo na sessão.
    let id: UUID
    var name: String
    var color: ProfileColor
    var symbol: String
    var hasOwnLogins: Bool
    let isPrivate: Bool
    var tabs: [Tab] = []
    /// A escolhida na janela que mostra o perfil: cada janela tem a sua.
    var selectedTabID: UUID?
    /// Abas mostradas lado a lado. Uma aba está em no máximo um par.
    var splits: [TabPair] = []

    init(id: UUID = UUID(),
         name: String,
         color: ProfileColor = .teal,
         symbol: String = "person.fill",
         hasOwnLogins: Bool = false,
         isPrivate: Bool = false) {
        self.id = id
        self.name = name
        self.color = color
        self.symbol = symbol
        self.hasOwnLogins = hasOwnLogins
        self.isPrivate = isPrivate
    }

    /// Abas na ordem em que aparecem: fixadas primeiro.
    @MainActor
    var orderedTabs: [Tab] {
        tabs.filter { $0.isPinned } + tabs.filter { !$0.isPinned }
    }

    func pair(of id: UUID) -> TabPair? { splits.first { $0.contains(id) } }

    /// Agrupa as abas da lista: um par ocupa uma linha só, no lugar da primeira das duas.
    /// Com uma fixada e outra não, cada uma fica na sua seção.
    @MainActor
    func rows(_ list: [Tab]) -> [TabRowGroup] {
        var shown = Set<UUID>()
        return list.compactMap { tab in
            guard !shown.contains(tab.id) else { return nil }
            if let pair = pair(of: tab.id),
               let left = list.first(where: { $0.id == pair.left }),
               let right = list.first(where: { $0.id == pair.right }) {
                shown.formUnion([left.id, right.id])
                return TabRowGroup(tabs: [left, right])
            }
            shown.insert(tab.id)
            return TabRowGroup(tabs: [tab])
        }
    }
}

/// Dividir tela: a aba da esquerda e a da direita.
struct TabPair: Equatable {
    var left: UUID
    var right: UUID

    func contains(_ id: UUID) -> Bool { left == id || right == id }
    func partner(of id: UUID) -> UUID { left == id ? right : left }
}

/// Uma linha da lista de abas: uma aba sozinha ou um par dividido.
struct TabRowGroup: Identifiable {
    let tabs: [Tab]
    var id: UUID { tabs[0].id }
}
