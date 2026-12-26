import AppKit
import WebKit

/// Responde aos eventos de navegação e de interface de todas as abas.
@MainActor
final class WebDelegate: NSObject, WKNavigationDelegate, WKUIDelegate, WKScriptMessageHandler {
    /// O da janela principal, que acha a aba de qualquer página.
    weak var store: BrowserStore?

    /// A janela em que a página está.
    private func owner(of webView: WKWebView) -> BrowserStore? { store?.tab(for: webView)?.owner }

    private let webSchemes: Set<String> = ["http", "https", "about", "blob", "data", "file", "webkit-extension"]

    // MARK: Navegação

    func webView(_ webView: WKWebView,
                 decidePolicyFor navigationAction: WKNavigationAction) async -> WKNavigationActionPolicy {
        guard let url = navigationAction.request.url else { return .cancel }
        if navigationAction.shouldPerformDownload { return .download }

        if !webSchemes.contains(url.scheme?.lowercased() ?? "") {
            // KVC porque a origem pode faltar, embora o WebKit a declare como sempre presente.
            let source = navigationAction.value(forKey: "sourceFrame") as? WKFrameInfo
            Task { await openExternally(url, from: webView, source: source?.securityOrigin.host) }
            return .cancel
        }

        // ⌘ clique abre em segundo plano; ⌘⇧ clique abre e já mostra; ⌥⌘ clique, na janela rápida.
        let flags = navigationAction.modifierFlags
        if navigationAction.navigationType == .linkActivated, flags.contains(.command), !canOpenApart(url, from: webView) {
            return .cancel
        }
        if navigationAction.navigationType == .linkActivated, flags.contains([.command, .option]) {
            owner(of: webView)?.openLittleWindow(url, from: store?.tab(for: webView))
            return .cancel
        }
        if navigationAction.navigationType == .linkActivated, flags.contains(.command) {
            owner(of: webView)?.newTab(url, select: flags.contains(.shift), after: store?.tab(for: webView))
            return .cancel
        }
        if navigationAction.targetFrame?.isMainFrame == true, let store {
            let isPrivate = store.tab(for: webView).map { store.isPrivate($0) } ?? false
            store.blocker.apply(to: webView.configuration.userContentController, host: url.host, isPrivate: isPrivate)
        }
        return .allow
    }

    func webView(_ webView: WKWebView,
                 decidePolicyFor navigationResponse: WKNavigationResponse) async -> WKNavigationResponsePolicy {
        if !navigationResponse.canShowMIMEType { return .download }
        if let http = navigationResponse.response as? HTTPURLResponse,
           let disposition = http.value(forHTTPHeaderField: "Content-Disposition"),
           disposition.lowercased().hasPrefix("attachment") {
            return .download
        }
        return .allow
    }

    func webView(_ webView: WKWebView, navigationAction: WKNavigationAction, didBecome download: WKDownload) {
        track(download, from: webView)
    }

    func webView(_ webView: WKWebView, navigationResponse: WKNavigationResponse, didBecome download: WKDownload) {
        track(download, from: webView)
    }

    private func track(_ download: WKDownload, from webView: WKWebView) {
        guard let store else { return }
        let tab = store.tab(for: webView)
        // O endereço da aba, e não o da WebView: este pode já ser o do arquivo.
        store.downloads.track(download, site: tab?.url?.host, isPrivate: tab.map { store.isPrivate($0) } ?? false)
    }

    func webView(_ webView: WKWebView, didStartProvisionalNavigation navigation: WKNavigation!) {
        store?.tab(for: webView)?.errorMessage = nil
    }

    func webView(_ webView: WKWebView, didCommit navigation: WKNavigation!) {
        guard let store, let tab = store.tab(for: webView) else { return }
        if let url = webView.url { tab.url = url }
        tab.title = webView.url?.host ?? "Nova aba"
        tab.failedURL = nil
        tab.draftFrames = []
        // Mantém o ícone salvo enquanto a pessoa continua no mesmo site.
        if let icon = store.favicons.cached(for: webView.url) {
            tab.favicon = icon
        } else if tab.iconHost != webView.url?.host {
            tab.favicon = nil
        }
        tab.iconHost = webView.url?.host
    }

    func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) {
        guard let store, let tab = store.tab(for: webView) else { return }
        store.favicons.fetch(for: tab)
        if let url = webView.url { store.record(url, title: tab.title, for: tab) }
        store.scheduleSave()
    }

    func webView(_ webView: WKWebView,
                 didFailProvisionalNavigation navigation: WKNavigation!,
                 withError error: Error) {
        show(error, in: webView)
    }

    func webView(_ webView: WKWebView, didFail navigation: WKNavigation!, withError error: Error) {
        show(error, in: webView)
    }

    func webViewWebContentProcessDidTerminate(_ webView: WKWebView) {
        store?.tab(for: webView)?.errorMessage = "Esta página parou de funcionar."
    }

    private func show(_ error: Error, in webView: WKWebView) {
        let error = error as NSError
        // Navegação cancelada ou transformada em download não é falha.
        if error.domain == NSURLErrorDomain, error.code == NSURLErrorCancelled { return }
        if error.domain == "WebKitErrorDomain", error.code == 102 || error.code == 204 { return }

        guard let tab = store?.tab(for: webView) else { return }
        let failed = error.userInfo[NSURLErrorFailingURLErrorKey] as? URL
        tab.failedURL = failed
        tab.errorMessage = [failed?.host, error.localizedDescription].compactMap { $0 }.joined(separator: "\n")
    }

    /// Aviso do script em Drafts: a pessoa digitou algo neste quadro.
    func userContentController(_ controller: WKUserContentController, didReceive message: WKScriptMessage) {
        guard let webView = message.webView else { return }
        store?.tab(for: webView)?.draftFrames.append(message.frameInfo)
    }

    /// Abrir em outra aba ou janela é um carregamento feito pelo app, sem as travas do WebKit:
    /// uma página da web não pode usá-lo para chegar a data: ou a arquivos do Mac.
    private func canOpenApart(_ url: URL, from webView: WKWebView) -> Bool {
        switch url.scheme?.lowercased() {
        case "http", "https": return true
        case "file": return webView.url?.isFileURL == true
        default: return false
        }
    }

    /// mailto:, tel:, zoommtg:… só abrem outro app com confirmação, uma por vez em cada aba.
    private func openExternally(_ url: URL, from webView: WKWebView, source: String?) async {
        guard let window = webView.window, let tab = store?.tab(for: webView), !tab.isAskingForApp,
              let app = NSWorkspace.shared.urlForApplication(toOpen: url) else { return }
        let page = tab.url?.host ?? ""
        guard !tab.hostsWithoutApps.contains(page) else { return }

        let name = FileManager.default.displayName(atPath: app.path)
        let host = source.flatMap { $0.isEmpty ? nil : $0 } ?? (page.isEmpty ? "Esta página" : page)
        let alert = NSAlert()
        alert.messageText = "Abrir em \(name)?"
        alert.informativeText = "\(host) quer abrir este link em outro aplicativo:\n\(url.absoluteString.prefix(200))"
        alert.addButton(withTitle: "Abrir")
        alert.addButton(withTitle: "Cancelar")
        alert.showsSuppressionButton = true
        alert.suppressionButton?.title = "Ignorar novos pedidos deste site nesta aba"

        tab.isAskingForApp = true
        let response = await alert.beginSheetModal(for: window)
        tab.isAskingForApp = false
        if alert.suppressionButton?.state == .on { tab.hostsWithoutApps.insert(page) }
        if response == .alertFirstButtonReturn { NSWorkspace.shared.open(url) }
    }

    // MARK: Interface

    func webView(_ webView: WKWebView,
                 createWebViewWith configuration: WKWebViewConfiguration,
                 for navigationAction: WKNavigationAction,
                 windowFeatures: WKWindowFeatures) -> WKWebView? {
        owner(of: webView)?.openPopup(configuration: configuration, from: webView)
    }

    func webViewDidClose(_ webView: WKWebView) {
        guard let store, let tab = store.tab(for: webView) else { return }
        store.close(tab, remember: false)
    }

    // Caixas de diálogo de abas em segundo plano (sem janela) são dispensadas.

    func webView(_ webView: WKWebView,
                 runJavaScriptAlertPanelWithMessage message: String,
                 initiatedByFrame frame: WKFrameInfo) async {
        let alert = makeAlert(message, frame: frame)
        alert.addButton(withTitle: "OK")
        _ = await present(alert, from: webView, frame: frame)
    }

    func webView(_ webView: WKWebView,
                 runJavaScriptConfirmPanelWithMessage message: String,
                 initiatedByFrame frame: WKFrameInfo) async -> Bool {
        let alert = makeAlert(message, frame: frame)
        alert.addButton(withTitle: "OK")
        alert.addButton(withTitle: "Cancelar")
        return await present(alert, from: webView, frame: frame) == .alertFirstButtonReturn
    }

    func webView(_ webView: WKWebView,
                 runJavaScriptTextInputPanelWithPrompt prompt: String,
                 defaultText: String?,
                 initiatedByFrame frame: WKFrameInfo) async -> String? {
        let field = NSTextField(frame: NSRect(x: 0, y: 0, width: 260, height: 24))
        field.stringValue = defaultText ?? ""
        let alert = makeAlert(prompt, frame: frame)
        alert.addButton(withTitle: "OK")
        alert.addButton(withTitle: "Cancelar")
        alert.accessoryView = field
        alert.window.initialFirstResponder = field
        return await present(alert, from: webView, frame: frame) == .alertFirstButtonReturn ? field.stringValue : nil
    }

    /// Um site que chama alert() sem parar prenderia a janela: a pessoa pode silenciá-lo na aba.
    /// Devolve nil quando o diálogo não aparece.
    private func present(_ alert: NSAlert, from webView: WKWebView, frame: WKFrameInfo) async -> NSApplication.ModalResponse? {
        let host = frame.securityOrigin.host
        guard let window = webView.window, let tab = store?.tab(for: webView),
              !tab.hostsWithoutDialogs.contains(host) else { return nil }
        alert.showsSuppressionButton = true
        alert.suppressionButton?.title = "Não mostrar mais avisos deste site nesta aba"
        let response = await alert.beginSheetModal(for: window)
        if alert.suppressionButton?.state == .on { tab.hostsWithoutDialogs.insert(host) }
        return response
    }

    func webView(_ webView: WKWebView,
                 runOpenPanelWith parameters: WKOpenPanelParameters,
                 initiatedByFrame frame: WKFrameInfo) async -> [URL]? {
        guard let window = webView.window else { return nil }
        let panel = NSOpenPanel()
        panel.allowsMultipleSelection = parameters.allowsMultipleSelection
        panel.canChooseDirectories = parameters.allowsDirectories
        panel.canChooseFiles = true
        let response = await panel.beginSheetModal(for: window)
        return response == .OK ? panel.urls : nil
    }

    private func makeAlert(_ message: String, frame: WKFrameInfo) -> NSAlert {
        let host = frame.securityOrigin.host
        let alert = NSAlert()
        alert.messageText = host.isEmpty ? "Mensagem da página" : "\(host) diz:"
        alert.informativeText = message
        return alert
    }
}
