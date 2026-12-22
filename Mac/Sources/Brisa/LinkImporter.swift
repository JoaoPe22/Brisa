import Foundation

/// Lê todos os links http e https de um arquivo exportado (texto, HTML, JSON…).
enum LinkImporter {
    static func loadLinks(from file: URL) throws -> [URL] {
        let text = String(decoding: try Data(contentsOf: file), as: UTF8.self)
            .replacingOccurrences(of: "\\/", with: "/")
        let regex = try NSRegularExpression(pattern: "https?://[^\\s\"'<>\\\\)\\]]+")
        let range = NSRange(text.startIndex..., in: text)
        var seen = Set<String>()
        var links: [URL] = []
        for match in regex.matches(in: text, range: range) {
            guard let swiftRange = Range(match.range, in: text) else { continue }
            let address = String(text[swiftRange]).replacingOccurrences(of: "&amp;", with: "&")
            if seen.insert(address).inserted, let url = URL(string: address) { links.append(url) }
        }
        return links
    }
}
