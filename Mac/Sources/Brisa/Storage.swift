import Foundation

struct SavedTab: Codable {
    var url: String?
    var title: String
    var isPinned: Bool
    // Opcionais: não existiam na versão 0.2.
    var homeURL: String?
    var icon: Data?
}

struct SavedSpace: Codable {
    // Opcionais: não existiam na versão 0.1.
    var id: UUID?
    var color: ProfileColor?
    var symbol: String?
    var hasOwnLogins: Bool?
    var name: String
    var tabs: [SavedTab]
    var selectedIndex: Int?
    // Opcional: não existia na versão 0.6. Cada par são as posições das duas abas.
    var splits: [[Int]]?
}

struct SavedSession: Codable {
    var spaces: [SavedSpace]
    var currentIndex: Int
}

/// Arquivos JSON em ~/Library/Application Support/Brisa.
enum Storage {
    static let folder: URL = {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        let folder = base.appendingPathComponent("Brisa", isDirectory: true)
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        // Histórico e abas são pessoais: só o dono entra na pasta, inclusive nas já existentes.
        try? FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: folder.path)
        return folder
    }()

    static func load<T: Decodable>(_ type: T.Type, from name: String) -> T? {
        let file = folder.appendingPathComponent(name)
        guard let data = try? Data(contentsOf: file) else { return nil }
        do {
            return try JSONDecoder().decode(type, from: data)
        } catch {
            // Guarda o arquivo ilegível em vez de sobrescrever as abas da pessoa.
            let stamp = Int(Date().timeIntervalSince1970)
            let backup = folder.appendingPathComponent("\(name).\(stamp).bak")
            try? FileManager.default.moveItem(at: file, to: backup)
            return nil
        }
    }

    static func delete(_ name: String) {
        try? FileManager.default.removeItem(at: folder.appendingPathComponent(name))
    }

    /// Apaga as cópias ilegíveis que `load` guardou deste arquivo.
    static func deleteBackups(of name: String) {
        let files = (try? FileManager.default.contentsOfDirectory(atPath: folder.path)) ?? []
        for file in files where file.hasPrefix(name + ".") && file.hasSuffix(".bak") { delete(file) }
    }

    static func save<T: Encodable>(_ value: T, to name: String) {
        do {
            let data = try JSONEncoder().encode(value)
            try data.write(to: folder.appendingPathComponent(name), options: .atomic)
        } catch {
            NSLog("Brisa: falha ao salvar %@: %@", name, error.localizedDescription)
        }
    }
}
