import Foundation

enum SearchEngine: Int, CaseIterable {
    case google, duckDuckGo

    var name: String {
        switch self {
        case .google: return "Google"
        case .duckDuckGo: return "DuckDuckGo"
        }
    }

    private var base: String {
        switch self {
        case .google: return "https://www.google.com/search"
        case .duckDuckGo: return "https://duckduckgo.com/"
        }
    }

    func url(for query: String) -> URL {
        var parts = URLComponents(string: base)!
        parts.queryItems = [URLQueryItem(name: "q", value: query)]
        // URLComponents não codifica "+", e os buscadores o leem como espaço ("c++").
        parts.percentEncodedQuery = parts.percentEncodedQuery?.replacingOccurrences(of: "+", with: "%2B")
        return parts.url!
    }

    static var current: SearchEngine {
        get { SearchEngine(rawValue: UserDefaults.standard.integer(forKey: "searchEngine")) ?? .google }
        set { UserDefaults.standard.set(newValue.rawValue, forKey: "searchEngine") }
    }
}

/// Decide se o que foi digitado é um endereço ou uma pesquisa.
enum AddressParser {
    /// Terminações que parecem domínio mas quase sempre são pesquisa ("node.js").
    private static let fileExtensions: Set<String> = [
        "js", "ts", "jsx", "tsx", "json", "html", "css", "php", "sql", "txt", "pdf",
        "xml", "exe", "dll", "csv", "docx", "xlsx"
    ]

    static func url(from input: String) -> URL? {
        let text = input.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { return nil }

        let lower = text.lowercased()
        if ["http://", "https://", "file://", "about:"].contains(where: { lower.hasPrefix($0) }) {
            return makeURL(text) ?? SearchEngine.current.url(for: text)
        }
        if let scheme = schemeForBareAddress(text), let url = makeURL(scheme + text) {
            return url
        }
        return SearchEngine.current.url(for: text)
    }

    private static func schemeForBareAddress(_ text: String) -> String? {
        guard !text.contains(where: { $0.isWhitespace }), !text.contains("@") else { return nil }

        let end = text.firstIndex(where: { "/?#".contains($0) }) ?? text.endIndex
        let authority = text[..<end].split(separator: ":", omittingEmptySubsequences: false)
        guard let first = authority.first, authority.count <= 2 else { return nil }
        if authority.count == 2 {
            guard let port = Int(authority[1]), (1...65535).contains(port) else { return nil }
        }

        let host = first.lowercased()
        if host == "localhost" || host.hasSuffix(".localhost") || host.hasSuffix(".local") || host.hasSuffix(".test") {
            return "http://"
        }

        let labels = host.split(separator: ".", omittingEmptySubsequences: false).map(String.init)
        guard labels.count >= 2, labels.allSatisfy({ !$0.isEmpty }) else { return nil }

        if labels.count == 4, labels.allSatisfy({ UInt8($0) != nil }) {
            return "http://"
        }

        let tld = labels[labels.count - 1]
        guard tld.count >= 2, tld.allSatisfy({ $0.isLetter }) else { return nil }
        let isOnlyHost = end == text.endIndex && authority.count == 1
        if isOnlyHost, labels.count == 2, fileExtensions.contains(tld) { return nil }
        return "https://"
    }

    private static func makeURL(_ string: String) -> URL? {
        if let url = URL(string: string) { return url }
        var allowed = CharacterSet.urlQueryAllowed
        allowed.insert(charactersIn: "#%")
        return string.addingPercentEncoding(withAllowedCharacters: allowed).flatMap { URL(string: $0) }
    }
}
