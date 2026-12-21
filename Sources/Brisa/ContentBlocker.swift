import Foundation
import WebKit

/// Bloqueia rastreadores e anúncios com o bloqueador nativo do WebKit.
/// As regras rodam dentro do motor, sem JavaScript extra. Uma lista mínima vem no app;
/// as completas (EasyList e EasyPrivacy, as mesmas do uBlock) são baixadas toda semana.
@MainActor
final class ContentBlocker {
    private struct Source {
        let id: String
        let url: URL
    }

    private static let sources = [
        Source(id: "easylist", url: URL(string: "https://easylist.to/easylist/easylist.txt")!),
        Source(id: "easyprivacy", url: URL(string: "https://easylist.to/easylist/easyprivacy.txt")!)
    ]
    private static let updateInterval: TimeInterval = 7 * 86_400

    private var lists: [String: WKContentRuleList] = [:]
    private var isUpdating = false

    var isEnabled: Bool {
        get { UserDefaults.standard.object(forKey: "blockerEnabled") as? Bool ?? true }
        set { UserDefaults.standard.set(newValue, forKey: "blockerEnabled") }
    }

    /// Sites em que a pessoa desligou o bloqueador.
    private var allowedHosts: [String] {
        get { UserDefaults.standard.stringArray(forKey: "blockerAllowedHosts") ?? [] }
        set { UserDefaults.standard.set(newValue, forKey: "blockerAllowedHosts") }
    }

    /// Exceções feitas na navegação anônima: ficam só na memória e somem quando ela fecha.
    private var privateAllowedHosts: Set<String> = []

    func isAllowed(_ host: String?, isPrivate: Bool) -> Bool {
        guard let host else { return false }
        return allowedHosts.contains(host) || (isPrivate && privateAllowedHosts.contains(host))
    }

    /// No anônimo, nunca grava um site novo no disco; só tira um que já estava lá.
    func toggleAllowed(_ host: String, isPrivate: Bool) {
        if allowedHosts.contains(host) {
            allowedHosts.removeAll { $0 == host }
        } else if !isPrivate {
            allowedHosts.append(host)
        } else if privateAllowedHosts.remove(host) == nil {
            privateAllowedHosts.insert(host)
        }
    }

    func forgetPrivate() {
        privateAllowedHosts.removeAll()
    }

    /// Para mudar a lista mínima, edite aqui e aumente `version`.
    private static let version = 2
    private static let domains = [
        "doubleclick.net", "googlesyndication.com", "googleadservices.com",
        "google-analytics.com", "googletagmanager.com", "googletagservices.com",
        "adservice.google.com", "connect.facebook.net", "scorecardresearch.com",
        "criteo.com", "criteo.net", "taboola.com", "outbrain.com", "adnxs.com",
        "rubiconproject.com", "pubmatic.com", "openx.net", "casalemedia.com",
        "amazon-adsystem.com", "adsrvr.org", "hotjar.com", "clarity.ms",
        "quantserve.com", "quantcount.com", "moatads.com", "smartadserver.com",
        "teads.tv", "bat.bing.com", "analytics.tiktok.com", "mgid.com",
        "onesignal.com", "navdmp.com", "tailtarget.com"
    ]

    /// Carrega o que já está compilado; na primeira vez, compila a lista mínima (é rápido).
    func prepare() async {
        let basic = "brisa-\(Self.version)"
        if let saved = await Self.lookUp(basic) {
            lists[basic] = saved
        } else {
            lists[basic] = await compile(Self.domains.map { "||\($0)^$third-party" }.joined(separator: "\n"), as: basic)
        }
        for source in Self.sources { lists[source.id] = await Self.lookUp(source.id) }
    }

    /// Baixa e recompila as listas vencidas. Devolve true se algo mudou.
    func updateIfNeeded() async -> Bool {
        guard isEnabled, !isUpdating else { return false }
        isUpdating = true
        defer { isUpdating = false }
        var changed = false
        for source in Self.sources {
            let key = "blockerUpdated-\(source.id)"
            let last = UserDefaults.standard.object(forKey: key) as? Date ?? .distantPast
            if lists[source.id] != nil, Date().timeIntervalSince(last) < Self.updateInterval { continue }
            guard let (data, response) = try? await URLSession.shared.data(from: source.url),
                  (response as? HTTPURLResponse)?.statusCode == 200,
                  data.starts(with: Data("[Adblock".utf8)),
                  let list = await compile(String(decoding: data, as: UTF8.self), as: source.id) else { continue }
            lists[source.id] = list
            UserDefaults.standard.set(Date(), forKey: key)
            changed = true
        }
        return changed
    }

    func compile(_ text: String, as id: String) async -> WKContentRuleList? {
        let json = await Task.detached(priority: .utility) { () -> String? in
            guard let data = try? JSONSerialization.data(withJSONObject: FilterList.rules(from: text)) else { return nil }
            return String(data: data, encoding: .utf8)
        }.value
        guard let json else { return nil }
        return await withCheckedContinuation { done in
            WKContentRuleListStore.default().compileContentRuleList(
                forIdentifier: id, encodedContentRuleList: json
            ) { list, error in
                if let error { NSLog("Brisa: lista %@ não compilou: %@", id, error.localizedDescription) }
                done.resume(returning: list)
            }
        }
    }

    private static func lookUp(_ id: String) async -> WKContentRuleList? {
        await withCheckedContinuation { done in
            WKContentRuleListStore.default().lookUpContentRuleList(forIdentifier: id) { list, _ in
                done.resume(returning: list)
            }
        }
    }

    /// Deixa a WebView com as regras certas para o site que ela vai abrir.
    /// ponytail: pop-ups dividem o controlador com a aba de origem, então a exceção vale para os dois.
    func apply(to controller: WKUserContentController, host: String?, isPrivate: Bool) {
        controller.removeAllContentRuleLists()
        guard isEnabled, !isAllowed(host, isPrivate: isPrivate) else { return }
        lists.values.forEach { controller.add($0) }
    }
}
