import AppKit
import Combine
import CoreServices
import WebKit

@MainActor
final class DownloadItem: ObservableObject, Identifiable {
    enum State: Equatable {
        case running
        case finished
        case failed(String)
    }

    let id = UUID()
    let download: WKDownload
    /// Site em que o download começou.
    let site: String?
    let isPrivate: Bool
    @Published var filename = "Baixando…"
    @Published var progress = 0.0
    @Published var state = State.running
    var destination: URL?
    var progressObserver: AnyCancellable?
    var leavesWhenDone = false

    init(download: WKDownload, site: String?, isPrivate: Bool) {
        self.download = download
        self.site = site
        self.isPrivate = isPrivate
    }
}

/// Salva os arquivos na pasta Downloads, sem sobrescrever os que já existem.
@MainActor
final class DownloadManager: NSObject, ObservableObject, WKDownloadDelegate {
    @Published private(set) var items: [DownloadItem] = []

    /// Resposta da pessoa para cada site, até o Brisa ser fechado. Vários downloads
    /// seguidos do mesmo site esperam a mesma pergunta.
    private var permissions: [String: Task<Bool, Never>] = [:]

    var hasRunning: Bool { items.contains { $0.state == .running } }

    func track(_ download: WKDownload, site: String?, isPrivate: Bool) {
        let item = DownloadItem(download: download, site: site, isPrivate: isPrivate)
        item.progressObserver = download.progress.publisher(for: \.fractionCompleted)
            .throttle(for: .milliseconds(250), scheduler: DispatchQueue.main, latest: true)
            .sink { [weak item] value in item?.progress = value }
        items.insert(item, at: 0)
        download.delegate = self
    }

    func remove(_ item: DownloadItem) {
        if item.state == .running { item.download.cancel(nil) }
        items.removeAll { $0.id == item.id }
    }

    /// Fim da navegação anônima: a lista não mostra mais o que foi baixado nela. Os que ainda
    /// estão em andamento terminam e saem da lista em seguida.
    func forgetPrivate() {
        items.removeAll { $0.isPrivate && $0.state != .running }
        items.filter { $0.isPrivate }.forEach { $0.leavesWhenDone = true }
        permissions = permissions.filter { !$0.key.hasPrefix(Self.privateMark) }
    }

    private static let privateMark = "anônima "

    private func isAllowed(_ site: String, isPrivate: Bool, in window: NSWindow?) async -> Bool {
        let key = (isPrivate ? Self.privateMark : "") + site
        if let answer = permissions[key] { return await answer.value }
        let question = Task<Bool, Never> { @MainActor in
            let alert = NSAlert()
            alert.messageText = "Permitir downloads de \(site.isEmpty ? "esta página" : site)?"
            alert.informativeText = "A resposta vale para este site até o Brisa ser fechado."
            alert.addButton(withTitle: "Permitir")
            alert.addButton(withTitle: "Recusar")
            guard let window else { return alert.runModal() == .alertFirstButtonReturn }
            return await alert.beginSheetModal(for: window) == .alertFirstButtonReturn
        }
        permissions[key] = question
        return await question.value
    }

    func reveal(_ item: DownloadItem) {
        guard item.state == .finished, let file = item.destination else { return }
        NSWorkspace.shared.activateFileViewerSelecting([file])
    }

    private func item(for download: WKDownload) -> DownloadItem? {
        items.first { $0.download === download }
    }

    // MARK: WKDownloadDelegate

    func download(_ download: WKDownload,
                  decideDestinationUsing response: URLResponse,
                  suggestedFilename: String) async -> URL? {
        guard let item = self.item(for: download) else { return nil }
        // Uma aba em segundo plano não tem janela: a pergunta aparece na principal.
        let window = download.webView?.window ?? NSApp.mainWindow
        guard await isAllowed(item.site ?? response.url?.host ?? "", isPrivate: item.isPrivate, in: window) else {
            items.removeAll { $0.id == item.id }
            return nil
        }
        // Cancelado na lista enquanto a pergunta estava aberta.
        guard items.contains(where: { $0.id == item.id }) else { return nil }
        let folder = FileManager.default.urls(for: .downloadsDirectory, in: .userDomainMask)[0]
        let destination = freeName(for: suggestedFilename, in: folder)
        item.filename = destination.lastPathComponent
        item.destination = destination
        return destination
    }

    func downloadDidFinish(_ download: WKDownload) {
        guard let item = self.item(for: download) else { return }
        if let file = item.destination {
            Self.quarantine(file, from: item.isPrivate ? nil : download.originalRequest?.url)
        }
        item.progress = 1
        item.state = .finished
        item.progressObserver = nil
        if item.leavesWhenDone { remove(item) }
        objectWillChange.send()
    }

    func download(_ download: WKDownload, didFailWithError error: Error, resumeData: Data?) {
        guard let item = self.item(for: download) else { return }
        item.state = .failed(error.localizedDescription)
        item.progressObserver = nil
        if item.leavesWhenDone { remove(item) }
        objectWillChange.send()
    }

    /// Quem grava o arquivo é o processo de rede do WebKit. Sem a marca de quarentena, um app
    /// baixado abriria sem passar pelo Gatekeeper. Uma marca que já exista fica como está;
    /// na navegação anônima, a marca não guarda o endereço de origem.
    private static func quarantine(_ file: URL, from source: URL?) {
        var file = file
        guard (try? file.resourceValues(forKeys: [.quarantinePropertiesKey]))?.quarantineProperties == nil else { return }
        var properties: [String: Any] = [kLSQuarantineTypeKey as String: kLSQuarantineTypeWebDownload as String]
        if let source { properties[kLSQuarantineDataURLKey as String] = source }
        var values = URLResourceValues()
        values.quarantineProperties = properties
        do {
            try file.setResourceValues(values)
        } catch {
            NSLog("Brisa: download sem quarentena: %@", error.localizedDescription)
        }
    }

    private func freeName(for suggested: String, in folder: URL) -> URL {
        let name = (suggested as NSString).lastPathComponent
        let safeName = name.isEmpty || name == "/" ? "download" : name
        let base = (safeName as NSString).deletingPathExtension
        let ext = (safeName as NSString).pathExtension

        var candidate = folder.appendingPathComponent(safeName)
        var number = 2
        // Um download que acabou de ser liberado ainda não criou o arquivo dele.
        while FileManager.default.fileExists(atPath: candidate.path)
                || items.contains(where: { $0.state == .running && $0.destination == candidate }) {
            let numbered = ext.isEmpty ? "\(base) \(number)" : "\(base) \(number).\(ext)"
            candidate = folder.appendingPathComponent(numbered)
            number += 1
        }
        return candidate
    }
}
