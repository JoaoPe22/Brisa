import AppKit
import Combine
import WebKit

/// Uma aba. Enquanto está suspensa, `webView` é nil e ela quase não ocupa memória.
@MainActor
final class Tab: ObservableObject, Identifiable {
    let id = UUID()

    @Published var title: String
    @Published var url: URL?
    @Published var isPinned: Bool {
        didSet { if isPinned != oldValue { homeURL = isPinned ? url : nil } }
    }
    @Published var favicon: SiteIcon?
    @Published var errorMessage: String?
    /// Site a que o ícone atual pertence.
    var iconHost: String?
    @Published private(set) var isLoading = false
    @Published private(set) var progress = 0.0
    @Published private(set) var canGoBack = false
    @Published private(set) var canGoForward = false
    @Published private(set) var hasOnlySecureContent = false
    @Published private(set) var webView: WKWebView?
    /// Imagem da página no ⌃Tab. A última fica, mesmo com a aba suspensa.
    @Published private(set) var preview: NSImage?

    /// Endereço de uma aba fixada: ela volta para cá ao ser descarregada.
    @Published var homeURL: URL?
    /// Endereço que não abriu, para "Tentar de novo". A barra continua no da página carregada.
    var failedURL: URL?
    /// Quadros da página em que a pessoa digitou algo.
    var draftFrames: [WKFrameInfo] = []
    /// Já há um pedido de abrir outro app na tela.
    var isAskingForApp = false
    /// Sites que a pessoa proibiu de pedir de novo, enquanto a aba existir.
    var hostsWithoutApps: Set<String> = []
    /// Sites que a pessoa silenciou (alert, confirm, prompt), enquanto a aba existir.
    var hostsWithoutDialogs: Set<String> = []
    /// O endereço mudou sem carregar outra página (sites de página única).
    var onInPageNavigation: ((Tab) -> Void)?

    /// Quando foi usada pela última vez; nunca, se ainda não carregou.
    var lastActive = Date.distantPast
    /// A janela em que a aba está. Na janela rápida, aquela de onde ela saiu.
    weak var owner: BrowserStore?
    /// Aba que abriu esta (logins em pop-up precisam da aba de origem viva).
    weak var opener: Tab?

    /// Histórico de voltar/avançar e rolagem, guardados durante a suspensão.
    private var interactionState: Any?
    private var zoom: CGFloat = 1
    private var bag = Set<AnyCancellable>()

    init(url: URL?, title: String? = nil, isPinned: Bool = false, homeURL: URL? = nil, icon: SiteIcon? = nil) {
        self.url = url
        self.title = title ?? url?.host ?? "Nova aba"
        self.isPinned = isPinned
        self.homeURL = isPinned ? homeURL ?? url : nil
        favicon = icon
        iconHost = url?.host
    }

    var markdownLink: String { "[\(title)](\(url?.absoluteString ?? ""))" }

    /// Funciona fora da tela: o WebKit desenha a imagem no próprio processo da página.
    func refreshPreview() {
        guard let webView else { return }
        let config = WKSnapshotConfiguration()
        config.snapshotWidth = 320
        webView.takeSnapshot(with: config) { [weak self] image, _ in
            if let image { self?.preview = image }
        }
    }

    func attach(_ webView: WKWebView) {
        bag.removeAll()
        lastActive = Date()
        self.webView = webView
        webView.pageZoom = zoom

        webView.publisher(for: \.title).sink { [weak self] value in
            if let value, !value.isEmpty { self?.title = value }
        }.store(in: &bag)
        webView.publisher(for: \.url).sink { [weak self, weak webView] value in
            guard let self, let value, value != self.url else { return }
            let old = self.url
            // Enquanto outro site não carrega, a página atual continua na tela e a barra
            // precisa dizer de quem ela é. O didCommit atualiza o endereço.
            let isSameSite = old?.scheme == value.scheme && old?.host == value.host && old?.port == value.port
            if webView?.isLoading == true, !isSameSite { return }
            self.url = value
            if webView?.isLoading == false, isSameSite, old?.path != value.path || old?.query != value.query {
                self.onInPageNavigation?(self)
            }
        }.store(in: &bag)
        webView.publisher(for: \.isLoading).sink { [weak self] value in
            self?.isLoading = value
        }.store(in: &bag)
        webView.publisher(for: \.estimatedProgress).sink { [weak self] value in
            self?.progress = value
        }.store(in: &bag)
        webView.publisher(for: \.canGoBack).sink { [weak self] value in
            self?.canGoBack = value
        }.store(in: &bag)
        webView.publisher(for: \.canGoForward).sink { [weak self] value in
            self?.canGoForward = value
        }.store(in: &bag)
        webView.publisher(for: \.hasOnlySecureContent).sink { [weak self] value in
            self?.hasOnlySecureContent = value
        }.store(in: &bag)
    }

    /// Carrega a página na WebView recém-criada, retomando o histórico se houver.
    func restore() {
        guard let webView else { return }
        if let state = interactionState {
            interactionState = nil
            webView.interactionState = state
        } else if let url {
            load(url)
        }
    }

    func load(_ url: URL) {
        errorMessage = nil
        failedURL = nil
        self.url = url
        guard let webView else { return }
        if url.isFileURL {
            webView.loadFileURL(url, allowingReadAccessTo: Self.readableArea(for: url))
        } else {
            webView.load(URLRequest(url: url))
        }
    }

    /// A pasta do arquivo, para achar imagens e estilos ao lado dele. Solto em uma pasta pessoal,
    /// só o próprio arquivo: um HTML baixado não precisa enxergar todos os Downloads.
    private static func readableArea(for file: URL) -> URL {
        let files = FileManager.default
        let names: [FileManager.SearchPathDirectory] = [.downloadsDirectory, .desktopDirectory, .documentDirectory]
        let personal = [files.homeDirectoryForCurrentUser] + names.flatMap { files.urls(for: $0, in: .userDomainMask) }
        let folder = file.deletingLastPathComponent()
        return personal.contains { $0.standardizedFileURL.path == folder.standardizedFileURL.path } ? file : folder
    }

    func reload() {
        // Depois de um erro não há página para recarregar: tenta o endereço de novo.
        if errorMessage != nil, let target = failedURL ?? url {
            load(target)
        } else {
            webView?.reload()
        }
    }

    func suspend() {
        guard let webView else { return }
        interactionState = webView.interactionState
        zoom = webView.pageZoom
        release(webView)
    }

    func discard() {
        interactionState = nil
        if let webView { release(webView) }
    }

    /// Descarrega uma aba fixada e a devolve ao endereço em que foi fixada.
    func returnHome() {
        discard()
        errorMessage = nil
        guard let homeURL, homeURL != url else { return }
        if homeURL.host != url?.host {
            title = homeURL.host ?? title
            favicon = nil
            iconHost = homeURL.host
        }
        url = homeURL
    }

    private func release(_ webView: WKWebView) {
        bag.removeAll()
        draftFrames = []
        webView.stopLoading()
        webView.navigationDelegate = nil
        webView.uiDelegate = nil
        webView.removeFromSuperview()
        self.webView = nil
        isLoading = false
        progress = 0
    }
}
