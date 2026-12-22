import SwiftUI

enum SettingsPane: String, CaseIterable, Identifiable {
    case general, appearance, tabs, profiles, privacy, extensions, shortcuts

    var id: String { rawValue }

    var title: String {
        switch self {
        case .general: return "Geral"
        case .appearance: return "Aparência"
        case .tabs: return "Abas"
        case .profiles: return "Perfis"
        case .privacy: return "Privacidade"
        case .extensions: return "Extensões"
        case .shortcuts: return "Atalhos"
        }
    }

    var symbol: String {
        switch self {
        case .general: return "gearshape"
        case .appearance: return "paintpalette"
        case .tabs: return "square.on.square"
        case .profiles: return "person.2"
        case .privacy: return "hand.raised"
        case .extensions: return "puzzlepiece.extension"
        case .shortcuts: return "keyboard"
        }
    }
}

/// Qual painel está aberto; o AppDelegate muda isto ao abrir os Ajustes em um ponto específico.
@MainActor
final class SettingsRouter: ObservableObject {
    @Published var pane = SettingsPane.general
}

/// Ações que precisam de janelas do sistema e ficam no AppDelegate.
struct SettingsActions {
    let importLinks: () -> Void
    let exportTabs: () -> Void
    let clearData: () -> Void
}

@MainActor
struct SettingsView: View {
    @ObservedObject var router: SettingsRouter
    let actions: SettingsActions

    var body: some View {
        NavigationSplitView {
            List(SettingsPane.allCases, selection: $router.pane) { pane in
                Label(pane.title, systemImage: pane.symbol).tag(pane)
            }
            .navigationSplitViewColumnWidth(190)
            .toolbar(removing: .sidebarToggle)
        } detail: {
            Group {
                switch router.pane {
                case .general: GeneralPane(actions: actions)
                case .appearance: AppearancePane()
                case .tabs: TabsPane()
                case .profiles: ProfilesPane()
                case .privacy: PrivacyPane(actions: actions)
                case .extensions: ExtensionsPane()
                case .shortcuts: ShortcutsPane()
                }
            }
            .navigationTitle(router.pane.title)
        }
        .frame(minWidth: 700, minHeight: 480)
    }
}

@MainActor
private struct GeneralPane: View {
    @EnvironmentObject private var prefs: Preferences
    @EnvironmentObject private var updater: Updater
    let actions: SettingsActions
    @State private var isDefault = false

    var body: some View {
        Form {
            Section("Navegador padrão") {
                LabeledContent(isDefault ? "O Brisa é o navegador padrão." : "Links de outros apps abrem em outro navegador.") {
                    Button("Tornar padrão") { makeDefault() }.disabled(isDefault)
                }
                Toggle("Abrir links de outros apps na janela rápida", isOn: $prefs.linksInLittleWindow)
            }
            if updater.isAvailable {
                Section {
                    Toggle("Procurar atualizações automaticamente", isOn: Binding(
                        get: { updater.checksAutomatically },
                        set: { updater.checksAutomatically = $0 }
                    ))
                    LabeledContent("Versão \(Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "")") {
                        Button("Procurar agora") { updater.check() }.disabled(!updater.canCheck)
                    }
                } header: {
                    Text("Atualizações")
                } footer: {
                    Text("Uma vez por dia, o Brisa consulta o endereço onde as versões novas são publicadas. Nada sobre a sua navegação é enviado. Antes de instalar, ele confere a assinatura de cada versão.")
                        .foregroundStyle(.secondary)
                }
            }
            Section("Pesquisa") {
                Picker("Buscador", selection: $prefs.searchEngine) {
                    ForEach(SearchEngine.allCases, id: \.self) { Text($0.name).tag($0) }
                }
            }
            Section("Importar e exportar") {
                LabeledContent("Arquivo com links") {
                    Button("Importar…", action: actions.importLinks)
                }
                LabeledContent("Perfis e abas do Brisa, em Markdown") {
                    Button("Exportar…", action: actions.exportTabs)
                }
            }
        }
        .formStyle(.grouped)
        .onAppear { refresh() }
    }

    private func refresh() {
        guard let sample = URL(string: "https://example.com"),
              let app = NSWorkspace.shared.urlForApplication(toOpen: sample) else { return }
        isDefault = app.standardizedFileURL == Bundle.main.bundleURL.standardizedFileURL
    }

    private func makeDefault() {
        Task {
            // O macOS pede a confirmação e aplica a http e https.
            try? await NSWorkspace.shared.setDefaultApplication(at: Bundle.main.bundleURL, toOpenURLsWithScheme: "http")
            refresh()
        }
    }
}

@MainActor
private struct AppearancePane: View {
    @EnvironmentObject private var prefs: Preferences

    var body: some View {
        Form {
            Section {
                Picker("Tema", selection: $prefs.theme) {
                    ForEach(Preferences.Theme.allCases, id: \.self) { Text($0.name).tag($0) }
                }
                .pickerStyle(.segmented)
                Toggle("Usar a cor do perfil na janela", isOn: $prefs.tintWindow)
                Toggle("Página em cartão arredondado", isOn: $prefs.floatingPage)
            }
            Section {
                Toggle("Animações", isOn: $prefs.animations)
            } footer: {
                Text("Desligue se o Mac engasgar ao abrir a barra lateral. Reduzir movimento, nos Ajustes do macOS, também desliga. Para trocar o vidro por cores sólidas, ligue lá Reduzir transparência.")
                    .foregroundStyle(.secondary)
            }
        }
        .formStyle(.grouped)
    }
}

@MainActor
private struct TabsPane: View {
    @EnvironmentObject private var prefs: Preferences

    var body: some View {
        Form {
            Section {
                Picker("Posição das abas", selection: $prefs.tabLayout) {
                    ForEach(Preferences.TabLayout.allCases, id: \.self) { Text($0.name).tag($0) }
                }
                .pickerStyle(.segmented)
                Toggle("Abas fixadas em grade de ícones", isOn: $prefs.pinnedGrid)
                    .disabled(prefs.tabLayout == .top)
            }
            Section {
                Picker("Suspender abas inativas", selection: $prefs.suspendMinutes) {
                    ForEach([5, 10, 30, 60], id: \.self) { Text("Após \($0) minutos").tag($0) }
                    Text("Nunca").tag(0)
                }
            } footer: {
                Text("Abas suspensas liberam memória e voltam ao clicar. As que tocam mídia, usam câmera ou têm formulário preenchido continuam ativas.")
                    .foregroundStyle(.secondary)
            }
        }
        .formStyle(.grouped)
    }
}

@MainActor
private struct ProfilesPane: View {
    @EnvironmentObject private var store: BrowserStore
    @State private var editedID: UUID?

    private var profiles: [Space] { store.spaces.filter { !$0.isPrivate } }

    var body: some View {
        let edited = profiles.first { $0.id == editedID } ?? profiles.first
        VStack(spacing: 0) {
            ScrollView(.horizontal) {
                HStack(spacing: 10) {
                    ForEach(profiles) { space in block(space, isEdited: space.id == edited?.id) }
                    addBlock
                }
                .padding(16)
            }
            .scrollIndicators(.never)
            if let edited {
                ProfileEditor(space: edited, canDelete: profiles.count > 1)
                    .id(edited.id)
            }
        }
        .onAppear { editedID = store.currentSpaceID }
    }

    private func block(_ space: Space, isEdited: Bool) -> some View {
        Button { editedID = space.id } label: {
            VStack(spacing: 8) {
                ProfileBadge(space: space, size: 40)
                Text(space.name).font(.system(size: 12, weight: .medium)).lineLimit(1)
            }
            .padding(10)
            .frame(width: 104, height: 92)
            .background(RoundedRectangle(cornerRadius: 12).fill(space.color.color.opacity(isEdited ? 0.20 : 0.08)))
            .overlay(RoundedRectangle(cornerRadius: 12).strokeBorder(space.color.color, lineWidth: isEdited ? 2 : 0))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(isEdited ? .isSelected : [])
    }

    private var addBlock: some View {
        Button {
            if let name = Dialogs.text("Nome do novo perfil", button: "Criar") {
                store.addSpace(name: name)
                editedID = store.currentSpaceID
            }
        } label: {
            VStack(spacing: 8) {
                Image(systemName: "plus").font(.system(size: 18, weight: .medium)).frame(width: 40, height: 40)
                Text("Novo perfil").font(.system(size: 12))
            }
            .foregroundStyle(.secondary)
            .frame(width: 104, height: 92)
            .background(RoundedRectangle(cornerRadius: 12).fill(Color.primary.opacity(0.05)))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }
}

@MainActor
private struct ProfileEditor: View {
    @EnvironmentObject private var store: BrowserStore
    let space: Space
    let canDelete: Bool

    var body: some View {
        Form {
            Section {
                TextField("Nome", text: Binding(
                    get: { space.name },
                    set: { newName in store.updateSpace(space.id) { $0.name = newName } }
                ))
                LabeledContent("Cor") {
                    HStack(spacing: 6) {
                        ForEach(ProfileColor.allCases, id: \.self) { color in colorButton(color) }
                    }
                }
                LabeledContent("Ícone") {
                    LazyVGrid(columns: Array(repeating: GridItem(.fixed(30), spacing: 4), count: 6), spacing: 4) {
                        ForEach(Space.symbols, id: \.self) { symbol in symbolButton(symbol) }
                    }
                    .frame(width: 204)
                }
            }
            Section {
                Toggle("Logins próprios", isOn: Binding(
                    get: { space.hasOwnLogins },
                    set: { store.setOwnLogins($0, for: space.id) }
                ))
            } footer: {
                Text("Ligado, este perfil tem cookies, contas e histórico separados. Ao mudar, as páginas abertas nele são recarregadas.")
                    .foregroundStyle(.secondary)
            }
            Section {
                Button("Excluir perfil…", role: .destructive) { delete() }
                    .disabled(!canDelete)
            }
        }
        .formStyle(.grouped)
    }

    private func colorButton(_ color: ProfileColor) -> some View {
        Button { store.updateSpace(space.id) { $0.color = color } } label: {
            Circle()
                .fill(color.color)
                .frame(width: 20, height: 20)
                .overlay {
                    if space.color == color {
                        Image(systemName: "checkmark").font(.system(size: 9, weight: .bold)).foregroundStyle(.white)
                    }
                }
        }
        .buttonStyle(.plain)
        .help(color.name)
        .accessibilityLabel(color.name)
    }

    private func symbolButton(_ symbol: String) -> some View {
        let isCurrent = space.symbol == symbol
        return Button { store.updateSpace(space.id) { $0.symbol = symbol } } label: {
            Image(systemName: symbol)
                .frame(width: 30, height: 28)
                .background(RoundedRectangle(cornerRadius: 6).fill(space.color.color.opacity(isCurrent ? 0.3 : 0)))
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(isCurrent ? .isSelected : [])
    }

    private func delete() {
        let extra = space.hasOwnLogins ? " Os logins e o histórico deste perfil também serão apagados." : ""
        let message = "\(space.tabs.count) abas serão fechadas.\(extra) Não dá para desfazer."
        if Dialogs.confirm("Excluir “\(space.name)”?", message, button: "Excluir") {
            store.deleteSpace(space.id)
        }
    }
}

@MainActor
private struct PrivacyPane: View {
    @EnvironmentObject private var store: BrowserStore
    @EnvironmentObject private var prefs: Preferences
    let actions: SettingsActions

    var body: some View {
        Form {
            Section {
                Toggle("Bloquear anúncios e rastreadores", isOn: Binding(
                    get: { store.blocker.isEnabled },
                    set: { _ in store.toggleBlocker() }
                ))
            } footer: {
                Text("Usa as listas EasyList e EasyPrivacy, baixadas de easylist.to toda semana. Se um site não funcionar direito, clique no escudo ao lado do endereço.")
                    .foregroundStyle(.secondary)
            }
            Section {
                Picker("Guardar histórico", selection: $prefs.historyDays) {
                    Text("Sem prazo").tag(0)
                    Text("Por 1 ano").tag(365)
                    Text("Por 3 meses").tag(90)
                    Text("Por 1 mês").tag(30)
                }
                .onChange(of: prefs.historyDays) { store.expireHistory() }
            } footer: {
                Text("Vale para todos os perfis. Ao escolher um prazo, as páginas mais antigas são apagadas na hora.")
                    .foregroundStyle(.secondary)
            }
            Section {
                LabeledContent("Histórico, cookies e cache do perfil “\(store.currentSpace?.name ?? "")”") {
                    Button("Limpar…", action: actions.clearData)
                }
            }
        }
        .formStyle(.grouped)
    }
}

@MainActor
private struct ExtensionsPane: View {
    @EnvironmentObject private var store: BrowserStore

    var body: some View {
        if #available(macOS 15.4, *) {
            ExtensionSettings(manager: store.extensions)
        } else {
            Form {
                Text("As extensões precisam do macOS 15.4 ou mais novo.").foregroundStyle(.secondary)
            }
            .formStyle(.grouped)
        }
    }
}

@MainActor
private struct ShortcutsPane: View {
    private let groups: [(String, [(String, String)])] = [
        ("Abas", [
            ("Nova aba", "⌘T ou ⌘N"),
            ("Fechar / reabrir aba", "⌘W ou botão do meio / ⇧⌘T"),
            ("Fechar abas não fixadas", "⇧⌘K"),
            ("Fixar ou desafixar aba", "⌘D"),
            ("Dividir tela / desfazer", "⌃⇧="),
            ("Próxima aba / aba anterior", "⌥⌘↓ / ⌥⌘↑"),
            ("Abas recentes (segure ⌃)", "⌃Tab / ⌃⇧Tab"),
            ("Aba 1 a 8 / última", "⌘1 a ⌘8 / ⌘9"),
            ("Abrir link em segundo plano", "⌘ + clique")
        ]),
        ("Perfis", [
            ("Próximo perfil / perfil anterior", "⌥⌘→ / ⌥⌘←"),
            ("Perfil 1 a 9", "⌃1 a ⌃9"),
            ("Navegação anônima", "⇧⌘N")
        ]),
        ("Janela rápida", [
            ("Nova janela rápida", "⌥⌘N"),
            ("Abrir link em janela rápida", "⌥⌘ + clique"),
            ("Levar a página para o perfil", "⌘O")
        ]),
        ("Navegação", [
            ("Ir para endereço", "⌘L"),
            ("Voltar / avançar", "⌘[ / ⌘] ou ⌘← / ⌘→"),
            ("Recarregar / sem cache", "⌘R / ⇧⌘R"),
            ("Parar de carregar", "⌘."),
            ("Histórico", "⌘Y"),
            ("Pasta Downloads", "⇧⌘J")
        ]),
        ("Página", [
            ("Buscar na página", "⌘F"),
            ("Buscar próximo / anterior", "⌘G / ⇧⌘G"),
            ("Ir para a seleção", "⌘J"),
            ("Copiar endereço", "⇧⌘C"),
            ("Copiar endereço como Markdown", "⌥⇧⌘C"),
            ("Copiar endereço como citação", "⌃⇧⌘C"),
            ("Colar sem formatação", "⇧⌘V"),
            ("Copiar imagem da página", "⇧⌘2"),
            ("Salvar página", "⇧⌘S"),
            ("Imprimir", "⌘P"),
            ("Ampliar / reduzir / original", "⌘+ / ⌘- / ⌘0")
        ]),
        ("Janela", [
            ("Modo foco (esconde as abas)", "⌘S"),
            ("Barra de navegação", "⇧⌘D"),
            ("Tela cheia", "⌃⌘F"),
            ("Fechar janela", "⇧⌘W"),
            ("Ajustes", "⌘,")
        ]),
        ("Desenvolvedor", [
            ("Inspetor / console", "⌥⌘I / ⌥⌘J"),
            ("Inspecionar elemento / código-fonte", "⌥⌘C / ⌥⌘U")
        ])
    ]

    var body: some View {
        Form {
            ForEach(groups, id: \.0) { group in
                Section(group.0) {
                    ForEach(group.1, id: \.0) { item in
                        LabeledContent(item.0) { Text(item.1).monospaced() }
                    }
                }
            }
        }
        .formStyle(.grouped)
    }
}
