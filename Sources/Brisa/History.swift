import Foundation

struct HistoryEntry: Codable {
    var url: String
    var title: String
    var visits: Int
    var lastVisit: Date
}

@MainActor
final class History {
    private var entries: [String: HistoryEntry] = [:]
    /// Título e endereço em minúsculas, prontos para a busca a cada tecla.
    private var texts: [String: NSString] = [:]
    private var saveTask: Task<Void, Never>?
    nonisolated static let limit = 10_000
    private let file: String

    init(file: String) {
        self.file = file
        let saved = Storage.load([HistoryEntry].self, from: file) ?? []
        for entry in saved { entries[entry.url] = entry }
    }

    func record(url: URL, title: String) {
        guard let scheme = url.scheme, scheme == "http" || scheme == "https" else { return }
        let key = url.absoluteString
        var entry = entries[key] ?? HistoryEntry(url: key, title: title, visits: 0, lastVisit: Date())
        entry.title = title
        entry.visits += 1
        entry.lastVisit = Date()
        entries[key] = entry
        texts[key] = nil

        trim()
        scheduleSave()
    }

    /// Aplica o prazo escolhido nos Ajustes ao que já está salvo.
    func expire() {
        trim()
        saveNow()
    }

    private func trim() {
        let days = UserDefaults.standard.integer(forKey: "historyDays")
        if days > 0 {
            let oldest = Date().addingTimeInterval(-Double(days) * 86_400)
            for item in entries.values where item.lastVisit < oldest {
                entries[item.url] = nil
                texts[item.url] = nil
            }
        }
        guard entries.count > Self.limit else { return }
        let excess = entries.count - Self.limit + Self.limit / 10
        for item in entries.values.sorted(by: { $0.lastVisit < $1.lastVisit }).prefix(excess) {
            entries[item.url] = nil
            texts[item.url] = nil
        }
    }

    func recent(limit: Int) -> [HistoryEntry] {
        Array(entries.values.sorted { $0.lastVisit > $1.lastVisit }.prefix(limit))
    }

    func search(_ query: String, limit: Int) -> [HistoryEntry] {
        let words = query.lowercased().split(separator: " ")
        guard !words.isEmpty else { return [] }
        let now = Date()

        func score(_ entry: HistoryEntry) -> Double {
            let days = now.timeIntervalSince(entry.lastVisit) / 86_400
            return Double(entry.visits) / (1 + days / 7)
        }

        let matches = entries.values.filter { entry in
            let text = texts[entry.url] ?? (entry.title + " " + entry.url).lowercased() as NSString
            texts[entry.url] = text
            return words.allSatisfy { text.range(of: String($0), options: .literal).location != NSNotFound }
        }
        return Array(matches.sorted { score($0) > score($1) }.prefix(limit))
    }

    func clear() {
        entries.removeAll()
        texts.removeAll()
        saveNow()
        Storage.deleteBackups(of: file)
    }

    func deleteFile() {
        saveTask?.cancel()
        entries.removeAll()
        texts.removeAll()
        Storage.delete(file)
        Storage.deleteBackups(of: file)
    }

    func saveNow() {
        saveTask?.cancel()
        Storage.save(Array(entries.values), to: file)
    }

    private func scheduleSave() {
        saveTask?.cancel()
        saveTask = Task { [weak self] in
            try? await Task.sleep(nanoseconds: 5_000_000_000)
            guard !Task.isCancelled else { return }
            self?.saveNow()
        }
    }
}
