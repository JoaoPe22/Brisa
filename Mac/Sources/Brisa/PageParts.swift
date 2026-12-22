import SwiftUI
import WebKit

/// Mostra a WKWebView da aba atual e troca a anterior sem recriar nada.
@MainActor
struct WebContainer: NSViewRepresentable {
    let webView: WKWebView?
    let takesFocus: Bool

    final class Coordinator {
        weak var current: WKWebView?
    }

    func makeCoordinator() -> Coordinator { Coordinator() }

    func makeNSView(context: Context) -> NSView {
        let view = NSView()
        view.autoresizesSubviews = true
        return view
    }

    func updateNSView(_ container: NSView, context: Context) {
        // Compara pela referência: em vídeo de tela cheia, o WebKit tira a view daqui.
        guard context.coordinator.current !== webView || (webView == nil && !container.subviews.isEmpty) else { return }
        container.subviews.forEach { $0.removeFromSuperview() }
        context.coordinator.current = webView
        guard let webView else { return }

        webView.frame = container.bounds
        webView.autoresizingMask = [.width, .height]
        container.addSubview(webView)
        if takesFocus {
            DispatchQueue.main.async { webView.window?.makeFirstResponder(webView) }
        }
    }
}

@MainActor
struct FindBar: View {
    @EnvironmentObject private var store: BrowserStore
    let tab: Tab
    let onClose: () -> Void
    @FocusState private var isFocused: Bool

    var body: some View {
        HStack(spacing: 8) {
            Image(systemName: "magnifyingglass").foregroundStyle(.secondary)
            TextField("Buscar na página", text: $store.findText)
                .textFieldStyle(.plain)
                .focused($isFocused)
                .onSubmit { store.find(in: tab) }
                .onExitCommand(perform: onClose)
            if store.findFailed { Text("Nada encontrado").font(.caption).foregroundStyle(.secondary) }
            Button { store.find(in: tab, backwards: true) } label: { Image(systemName: "chevron.up") }
                .help("Anterior (⇧⌘G)")
            Button { store.find(in: tab) } label: { Image(systemName: "chevron.down") }
                .help("Próximo (⌘G)")
            Button("OK", action: onClose)
        }
        .padding(.horizontal, 14)
        .frame(maxWidth: 420)
        .frame(height: 40)
        .glass(in: Capsule())
        .padding(12)
        .onAppear { isFocused = true }
    }
}

// MARK: Partes comuns à janela principal e à janela rápida

/// Voltar, avançar, recarregar, endereço e bloqueador.
@MainActor
struct NavigationBar: View {
    @EnvironmentObject private var store: BrowserStore
    @ObservedObject var tab: Tab
    let onEditAddress: () -> Void

    var body: some View {
        HStack(spacing: 8) {
            HStack(spacing: 2) {
                IconButton(symbol: "chevron.left", help: "Voltar (⌘[)") { tab.webView?.goBack() }
                    .disabled(!tab.canGoBack)
                IconButton(symbol: "chevron.right", help: "Avançar (⌘])") { tab.webView?.goForward() }
                    .disabled(!tab.canGoForward)
                IconButton(symbol: tab.isLoading ? "xmark" : "arrow.clockwise",
                           help: tab.isLoading ? "Parar (⌘.)" : "Recarregar (⌘R)") {
                    if tab.isLoading { tab.webView?.stopLoading() } else { tab.reload() }
                }
            }
            .padding(.horizontal, 4)
            .glass(in: Capsule(), interactive: true)
            addressButton
            if store.blocker.isEnabled, let host = tab.url?.host {
                let isAllowed = store.blocker.isAllowed(host, isPrivate: store.isPrivate(tab))
                IconButton(symbol: isAllowed ? "shield.slash" : "shield",
                           help: isAllowed ? "Bloquear anúncios em \(host)" : "Permitir anúncios em \(host)") {
                    store.toggleBlocker(for: tab)
                }
                .glass(in: Circle(), interactive: true)
            }
            if #available(macOS 15.4, *) {
                ExtensionButtons(manager: store.extensions, tab: tab)
            }
        }
    }

    private var addressButton: some View {
        Button(action: onEditAddress) {
            HStack(spacing: 6) {
                // Sem cadeado quando a página segura carregou algo por conexão insegura.
                if tab.url?.scheme == "https", tab.hasOnlySecureContent {
                    Image(systemName: "lock.fill").font(.system(size: 9)).foregroundStyle(.secondary)
                } else if tab.url?.scheme == "http" {
                    Text("Não seguro").font(.system(size: 11)).foregroundStyle(.orange)
                }
                Text(tab.url?.host ?? tab.url?.absoluteString ?? "Digite um endereço")
                    .font(.system(size: 12))
                    .lineLimit(1)
                    // O dono do site está no fim do domínio: "google.com.golpe.com" é de golpe.com.
                    .truncationMode(tab.url?.host == nil ? .tail : .head)
            }
            .padding(.horizontal, 12)
            .frame(maxWidth: .infinity)
            .frame(height: 28)
            .contentShape(Capsule())
        }
        .buttonStyle(.plain)
        .glass(in: Capsule(), interactive: true)
        .help(tab.url?.absoluteString ?? "")
    }
}

@MainActor
struct IconButton: View {
    let symbol: String
    let help: String
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: 13, weight: .medium))
                .frame(width: 28, height: 28)
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .help(help)
        .accessibilityLabel(help)
    }
}

@MainActor
struct ProgressLine: View {
    @EnvironmentObject private var prefs: Preferences
    @ObservedObject var tab: Tab
    let color: Color?

    var body: some View {
        GeometryReader { geometry in
            Rectangle()
                .fill(color ?? .accentColor)
                .frame(width: geometry.size.width * tab.progress)
                .opacity(tab.isLoading ? 1 : 0)
                .animation(prefs.motion, value: tab.progress)
        }
        .frame(height: 2)
    }
}

/// A página, ou o aviso de que ela não abriu.
@MainActor
struct PageContent: View {
    @ObservedObject var tab: Tab
    let takesFocus: Bool

    var body: some View {
        ZStack {
            WebContainer(webView: tab.webView, takesFocus: takesFocus)
            if let message = tab.errorMessage { errorView(message) }
        }
    }

    private func errorView(_ message: String) -> some View {
        VStack(spacing: 12) {
            Image(systemName: "wifi.exclamationmark")
                .font(.system(size: 36))
                .foregroundStyle(.secondary)
            Text("Não foi possível abrir a página").font(.title3.bold())
            Text(message)
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
                .frame(maxWidth: 420)
            Button("Tentar de novo") { tab.reload() }
        }
        .padding()
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(Color(nsColor: .windowBackgroundColor))
    }
}
