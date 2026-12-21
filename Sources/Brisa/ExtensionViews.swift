import SwiftUI
import WebKit

/// Ícones das extensões, ao lado do endereço. Clicar abre o popup da extensão ou faz a ação dela.
@available(macOS 15.4, *)
@MainActor
struct ExtensionButtons: View {
    @EnvironmentObject private var store: BrowserStore
    @ObservedObject var manager: ExtensionManager
    let tab: Tab

    var body: some View {
        let contexts = manager.loadedContexts
        if !contexts.isEmpty, !store.isPrivate(tab) {
            HStack(spacing: 2) {
                ForEach(contexts, id: \.uniqueIdentifier) { context in
                    ExtensionButton(manager: manager, context: context, tab: tab)
                }
            }
            .padding(.horizontal, 4)
            .glass(in: Capsule(), interactive: true)
        }
    }
}

@available(macOS 15.4, *)
@MainActor
private struct ExtensionButton: View {
    @EnvironmentObject private var store: BrowserStore
    @ObservedObject var manager: ExtensionManager
    let context: WKWebExtensionContext
    let tab: Tab
    @State private var anchor = PopupAnchor()

    var body: some View {
        let action = manager.action(of: context, in: tab)
        let name = context.webExtension.displayName ?? "Extensão"
        let label = action.map { $0.label.isEmpty ? name : $0.label } ?? name
        Button { manager.performAction(context, in: tab, from: anchor.view) } label: {
            icon(action)
                .frame(width: 28, height: 28)
                .overlay(alignment: .bottomTrailing) { badge(action?.badgeText ?? "") }
                .contentShape(Rectangle())
                .background(AnchorView(anchor: anchor))
        }
        .buttonStyle(.plain)
        .disabled(action?.isEnabled == false)
        .help(label)
        .accessibilityLabel(label)
        .contextMenu {
            if context.optionsPageURL != nil {
                Button("Opções de \(name)") { manager.openOptions(context) }
            }
            Button("Gerenciar extensões…") { store.openSettings(.extensions) }
        }
    }

    @ViewBuilder
    private func icon(_ action: WKWebExtension.Action?) -> some View {
        let size = CGSize(width: 16, height: 16)
        if let image = action?.icon(for: size) ?? context.webExtension.icon(for: size) {
            Image(nsImage: image).resizable().frame(width: 16, height: 16)
        } else {
            Image(systemName: "puzzlepiece.extension").font(.system(size: 13, weight: .medium))
        }
    }

    @ViewBuilder
    private func badge(_ text: String) -> some View {
        if !text.isEmpty {
            Text(text)
                .font(.system(size: 8, weight: .bold))
                .foregroundStyle(.white)
                .lineLimit(1)
                .padding(.horizontal, 3)
                .background(Capsule().fill(.red))
        }
    }
}

/// A view atrás do botão, para o popup saber onde abrir.
final class PopupAnchor {
    weak var view: NSView?
}

private struct AnchorView: NSViewRepresentable {
    let anchor: PopupAnchor

    func makeNSView(context: Context) -> NSView {
        let view = NSView()
        anchor.view = view
        return view
    }

    func updateNSView(_ view: NSView, context: Context) { anchor.view = view }
}

// MARK: Ajustes

@available(macOS 15.4, *)
@MainActor
struct ExtensionSettings: View {
    @ObservedObject var manager: ExtensionManager

    var body: some View {
        Form {
            Section {
                if manager.installed.isEmpty {
                    Text("Nenhuma extensão instalada.").foregroundStyle(.secondary)
                }
                ForEach(manager.installed) { item in row(item) }
            } footer: {
                Text("Extensões feitas para o Chrome funcionam quando usam recursos que o WebKit oferece; algumas podem não abrir ou funcionar só em parte. Elas não rodam nas abas anônimas.")
                    .foregroundStyle(.secondary)
            }
            Section {
                LabeledContent("Da Chrome Web Store") {
                    Button("Adicionar…") { addFromStore() }
                }
                LabeledContent("Pasta, .zip ou .crx") {
                    Button("Escolher…") { addFromFile() }
                }
                if manager.isInstalling {
                    ProgressView("Baixando…").controlSize(.small)
                }
            }
            .disabled(manager.isInstalling)
        }
        .formStyle(.grouped)
    }

    private func row(_ item: InstalledExtension) -> some View {
        let context = manager.contexts[item.id]
        return HStack(spacing: 10) {
            if let image = context?.webExtension.icon(for: CGSize(width: 28, height: 28)) {
                Image(nsImage: image).resizable().frame(width: 28, height: 28)
            } else {
                Image(systemName: "puzzlepiece.extension").font(.system(size: 20)).frame(width: 28, height: 28)
            }
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 6) {
                    Text(context?.webExtension.displayName ?? item.name)
                    if let version = context?.webExtension.displayVersion {
                        Text(version).foregroundStyle(.secondary)
                    }
                }
                if let problem = manager.problem(of: item) {
                    Label(problem, systemImage: "exclamationmark.triangle")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .lineLimit(2)
                        .help(problem)
                }
            }
            Spacer()
            if let context, context.optionsPageURL != nil {
                Button("Opções") { manager.openOptions(context) }
            }
            Button("Remover") {
                let message = "Os dados que ela guardou também serão apagados."
                if Dialogs.confirm("Remover “\(item.name)”?", message, button: "Remover") { manager.remove(item) }
            }
            Toggle("Ligada", isOn: Binding(
                get: { item.isEnabled },
                set: { manager.setEnabled($0, for: item) }
            ))
            .labelsHidden()
            .toggleStyle(.switch)
        }
    }

    private func addFromStore() {
        guard let input = Dialogs.text("Link da extensão na Chrome Web Store", button: "Adicionar") else { return }
        Task { await manager.install(fromStore: input) }
    }

    private func addFromFile() {
        let panel = NSOpenPanel()
        panel.message = "Escolha a pasta da extensão (com o manifest.json), um .zip ou um .crx"
        panel.canChooseDirectories = true
        guard panel.runModal() == .OK, let url = panel.url else { return }
        Task { await manager.install(from: url) }
    }
}
