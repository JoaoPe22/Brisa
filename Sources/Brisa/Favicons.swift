import AppKit
import WebKit

/// Ícone de um site. Guarda os bytes para ser salvo junto com a aba.
final class SiteIcon {
    let data: Data
    let image: NSImage

    init?(data: Data) {
        guard Self.isKnownFormat(data), let image = NSImage(data: data), image.isValid,
              // Um arquivo pequeno pode se abrir em uma imagem gigante.
              image.representations.allSatisfy({ $0.pixelsWide <= 1024 && $0.pixelsHigh <= 1024 }) else { return nil }
        // Alguns .ico passam de 100 KB; na sessão basta uma versão pequena.
        self.data = data.count <= 8_000 ? data : Self.smallPNG(image) ?? data
        image.size = NSSize(width: 16, height: 16)
        self.image = image
    }

    /// O ícone vem de qualquer site e é aberto fora do isolamento do WebKit:
    /// só passam PNG, ICO, JPEG e GIF, e não tudo o que o macOS sabe ler (PDF, TIFF, RAW…).
    private static func isKnownFormat(_ data: Data) -> Bool {
        let signatures: [[UInt8]] = [[0x89, 0x50, 0x4E, 0x47], [0, 0, 1, 0], [0xFF, 0xD8, 0xFF], [0x47, 0x49, 0x46, 0x38]]
        return signatures.contains { data.starts(with: $0) }
    }

    private static func smallPNG(_ image: NSImage) -> Data? {
        guard let bitmap = NSBitmapImageRep(
            bitmapDataPlanes: nil, pixelsWide: 32, pixelsHigh: 32, bitsPerSample: 8, samplesPerPixel: 4,
            hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0
        ) else { return nil }
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: bitmap)
        image.draw(in: NSRect(x: 0, y: 0, width: 32, height: 32))
        NSGraphicsContext.restoreGraphicsState()
        return bitmap.representation(using: .png, properties: [:])
    }
}

@MainActor
final class Favicons {
    private let cache = NSCache<NSString, SiteIcon>()
    private let session: URLSession = {
        let config = URLSessionConfiguration.ephemeral
        config.timeoutIntervalForRequest = 10
        config.timeoutIntervalForResource = 30
        // A sessão serve a todos os perfis: guardar algo aqui ligaria a navegação anônima à comum.
        config.httpCookieStorage = nil
        config.urlCredentialStorage = nil
        config.urlCache = nil
        return URLSession(configuration: config)
    }()

    private static let script = """
    (function () {
        var icons = Array.from(document.querySelectorAll('link[rel~="icon"]'))
            .filter(function (e) { return e.href && !/svg/i.test(e.type + e.href); });
        return icons.length ? icons[0].href : location.origin + '/favicon.ico';
    })()
    """

    init() {
        cache.countLimit = 200
    }

    func cached(for url: URL?) -> SiteIcon? {
        guard let host = url?.host else { return nil }
        return cache.object(forKey: host as NSString)
    }

    func fetch(for tab: Tab) {
        guard let webView = tab.webView, let host = webView.url?.host else { return }
        if let icon = cached(for: webView.url) {
            tab.favicon = icon
            return
        }
        webView.evaluateJavaScript(Self.script) { [weak self, weak tab] result, _ in
            // Só https: o endereço vem da página, e o ATS libera http apenas para a rede local,
            // o que deixaria um site fazer o Brisa acessar aparelhos e serviços da rede da pessoa.
            guard let self, let tab,
                  let address = result as? String, let url = URL(string: address),
                  url.scheme == "https" else { return }
            self.download(url, host: host, for: tab)
        }
    }

    private func download(_ url: URL, host: String, for tab: Tab) {
        Task { [weak self, weak tab] in
            guard let self,
                  let data = try? await Self.read(url, from: self.session),
                  let icon = SiteIcon(data: data) else { return }
            self.cache.setObject(icon, forKey: host as NSString)
            if tab?.url?.host == host { tab?.favicon = icon }
        }
    }

    /// Para no limite em vez de baixar tudo e só então conferir o tamanho.
    private nonisolated static func read(_ url: URL, from session: URLSession) async throws -> Data? {
        let limit = 500_000
        let (bytes, response) = try await session.bytes(from: url)
        defer { bytes.task.cancel() }
        guard response.expectedContentLength <= limit else { return nil }
        var data = Data()
        for try await byte in bytes {
            data.append(byte)
            if data.count > limit { return nil }
        }
        return data
    }
}
