import SwiftUI

/// Ícone colorido que representa um perfil.
@MainActor
struct ProfileBadge: View {
    let space: Space
    var size: CGFloat = 24

    var body: some View {
        Image(systemName: space.symbol)
            .font(.system(size: size * 0.46, weight: .semibold))
            .foregroundStyle(.white)
            .frame(width: size, height: size)
            .background(RoundedRectangle(cornerRadius: size * 0.3).fill(space.color.color))
            .accessibilityHidden(true)
    }
}

/// Botão com o perfil atual; abre a lista de perfis.
@MainActor
struct ProfileButton: View {
    @EnvironmentObject private var store: BrowserStore
    var showsName = true

    var body: some View {
        Button { store.showsProfiles.toggle() } label: {
            HStack(spacing: 8) {
                if let space = store.currentSpace {
                    ProfileBadge(space: space, size: 22)
                    if showsName {
                        Text(space.name).font(.system(size: 13, weight: .semibold)).lineLimit(1)
                    }
                }
                Image(systemName: "chevron.down")
                    .font(.system(size: 9, weight: .bold))
                    .foregroundStyle(.secondary)
            }
            .padding(.leading, 4)
            .padding(.trailing, 10)
            .frame(height: 30)
            .contentShape(Capsule())
        }
        .buttonStyle(.plain)
        .glass(in: Capsule(), interactive: true)
        .accessibilityLabel("Perfil: \(store.currentSpace?.name ?? "")")
        .popover(isPresented: $store.showsProfiles, arrowEdge: .bottom) {
            ProfileList()
                .environmentObject(store)
        }
    }
}

@MainActor
struct ProfileList: View {
    @EnvironmentObject private var store: BrowserStore

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            ForEach(store.spaces) { space in
                ProfileRow(space: space, isCurrent: space.id == store.currentSpaceID) {
                    store.showsProfiles = false
                    store.selectSpace(space.id)
                }
            }
            Divider().padding(.vertical, 4)
            action("plus", "Novo perfil…") {
                if let name = Dialogs.text("Nome do novo perfil", button: "Criar") { store.addSpace(name: name) }
            }
            action("eyeglasses", "Navegação anônima") { store.openPrivateSpace() }
            if store.spaces.contains(where: { $0.isPrivate }) {
                action("xmark.circle", "Encerrar navegação anônima") { store.closePrivateSpace() }
            }
            action("gearshape", "Gerenciar perfis…") { store.openSettings(.profiles) }
        }
        .padding(8)
        .frame(width: 270)
    }

    private func action(_ symbol: String, _ title: String, perform: @escaping () -> Void) -> some View {
        Button {
            store.showsProfiles = false
            perform()
        } label: {
            HStack(spacing: 10) {
                Image(systemName: symbol).foregroundStyle(.secondary).frame(width: 30)
                Text(title)
                Spacer()
            }
            .padding(.horizontal, 8)
            .frame(height: 30)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }
}

@MainActor
struct ProfileRow: View {
    let space: Space
    let isCurrent: Bool
    let select: () -> Void
    @State private var isHovering = false

    var body: some View {
        Button(action: select) {
            HStack(spacing: 10) {
                ProfileBadge(space: space, size: 30)
                VStack(alignment: .leading, spacing: 1) {
                    Text(space.name).font(.system(size: 13, weight: .medium)).lineLimit(1)
                    Text(detail).font(.system(size: 11)).foregroundStyle(.secondary)
                }
                Spacer()
                if isCurrent { Image(systemName: "checkmark").font(.system(size: 11, weight: .bold)) }
            }
            .padding(8)
            .background(
                RoundedRectangle(cornerRadius: 8)
                    .fill(space.color.color.opacity(isCurrent ? 0.18 : (isHovering ? 0.10 : 0)))
            )
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { isHovering = $0 }
        .accessibilityAddTraits(isCurrent ? .isSelected : [])
    }

    private var detail: String {
        let tabs = space.tabs.count == 1 ? "1 aba" : "\(space.tabs.count) abas"
        if space.isPrivate { return "\(tabs), sem histórico" }
        return space.hasOwnLogins ? "\(tabs), logins próprios" : "\(tabs), logins compartilhados"
    }
}
