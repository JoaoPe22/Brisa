import Foundation

/// Converte listas no formato do Adblock/uBlock (EasyList) para as regras nativas do WebKit.
/// O que o WebKit não sabe fazer (scripts, expressões regulares, :has-text) fica de fora.
enum FilterList {
    static func rules(from text: String) -> [[String: Any]] {
        var blocks: [[String: Any]] = []
        var allows: [[String: Any]] = []
        var hides: [(sites: [String], except: [String], selector: String)] = []
        var hideExceptions: [String: [String]] = [:]
        var pagesWithoutGeneric: [String] = []
        var pagesWithoutHiding: [String] = []
        var pagesWithoutBlocking: [String] = []

        text.enumerateLines { line, _ in
            guard !line.isEmpty, !line.hasPrefix("!"), !line.hasPrefix("[") else { return }

            if let mark = line.range(of: "#@#") {
                let sites = domains(line[..<mark.lowerBound], separator: ",").only
                hideExceptions[String(line[mark.upperBound...]), default: []] += sites
            } else if let mark = line.range(of: "##") {
                let selector = String(line[mark.upperBound...])
                let scope = line[..<mark.lowerBound]
                let sites = domains(scope, separator: ",")
                guard isSupported(selector), scope.isEmpty || !sites.only.isEmpty || !sites.except.isEmpty else { return }
                hides.append((sites.only, sites.except, selector))
            } else if !line.contains("#?#"), !line.contains("#$#") {
                let isException = line.hasPrefix("@@")
                let parts = split(isException ? line.dropFirst(2) : line[...])
                if isException, let host = wholeHost(parts.pattern) {
                    let options = Set(parts.options)
                    if !options.isDisjoint(with: ["generichide", "ghide"]) { pagesWithoutGeneric.append(host); return }
                    if !options.isDisjoint(with: ["elemhide", "ehide"]) { pagesWithoutHiding.append(host); return }
                    if !options.isDisjoint(with: ["document", "doc"]) { pagesWithoutBlocking.append(host); return }
                }
                guard let trigger = trigger(pattern: parts.pattern, options: parts.options) else { return }
                if isException {
                    allows.append(rule(trigger, "ignore-previous-rules"))
                } else {
                    blocks.append(rule(trigger, "block"))
                }
            }
        }

        // A ordem importa: "ignore-previous-rules" só anula o que veio antes.
        var result = blocks + allows
        // Um endereço aberto pela pessoa nunca é bloqueado, só o que as páginas carregam.
        result.append(rule(
            ["url-filter": ".*", "resource-type": ["document"], "load-context": ["top-frame"]],
            "ignore-previous-rules"
        ))

        var simple: [String] = []
        var specific: [[String: Any]] = []
        for hide in hides {
            let except = hide.except + (hideExceptions[hide.selector] ?? [])
            if !hide.sites.isEmpty {
                let sites = hide.sites.filter { !except.contains($0) }
                if !sites.isEmpty { specific.append(self.hide(hide.selector, ["if-domain": sites])) }
            } else if !except.isEmpty {
                result.append(self.hide(hide.selector, ["unless-domain": except]))
            } else if hide.selector.contains(":") {
                result.append(self.hide(hide.selector))
            } else {
                simple.append(hide.selector)
            }
        }
        // Agrupar reduz milhares de regras; um seletor inválido só derruba o próprio grupo.
        for start in stride(from: 0, to: simple.count, by: 50) {
            result.append(self.hide(simple[start..<min(start + 50, simple.count)].joined(separator: ", ")))
        }
        appendIgnore(pagesWithoutGeneric, onlyHiding: true, to: &result)
        result += specific
        appendIgnore(pagesWithoutHiding, onlyHiding: true, to: &result)
        appendIgnore(pagesWithoutBlocking, onlyHiding: false, to: &result)
        return result
    }

    // MARK: Partes de uma linha

    private static func split(_ line: Substring) -> (pattern: Substring, options: [String]) {
        guard let dollar = line.lastIndex(of: "$") else { return (line, []) }
        let options = line[line.index(after: dollar)...]
        guard let first = options.first, first.isLetter || first == "~" else { return (line, []) }
        return (line[..<dollar], options.split(separator: ",").map(String.init))
    }

    private static func domains(_ text: Substring, separator: Character) -> (only: [String], except: [String]) {
        var only: [String] = []
        var except: [String] = []
        for item in text.split(separator: separator) {
            let isExcluded = item.hasPrefix("~")
            let name = (isExcluded ? item.dropFirst() : item).lowercased()
            // "google.*" e expressões regulares não têm equivalente no WebKit.
            guard !name.isEmpty, name.utf8.allSatisfy(isHostByte) else { continue }
            if isExcluded { except.append("*" + name) } else { only.append("*" + name) }
        }
        return (only, except)
    }

    private static func isHostByte(_ byte: UInt8) -> Bool {
        switch byte {
        case UInt8(ascii: "a")...UInt8(ascii: "z"), UInt8(ascii: "0")...UInt8(ascii: "9"),
             UInt8(ascii: "."), UInt8(ascii: "-"), UInt8(ascii: "_"): return true
        default: return false
        }
    }

    /// "||site.com^" → "*site.com"
    private static func wholeHost(_ pattern: Substring) -> String? {
        guard pattern.hasPrefix("||") else { return nil }
        var host = pattern.dropFirst(2)
        if host.hasSuffix("^") { host = host.dropLast() }
        guard !host.isEmpty, host.utf8.allSatisfy(isHostByte) else { return nil }
        return "*" + host
    }

    private static let unsupportedSelectors = [
        ":has-text(", ":-abp-", ":style(", ":remove", ":matches-", ":upward(", ":xpath(",
        ":min-text", ":others(", ":watch-attr", ":contains("
    ]

    private static func isSupported(_ selector: String) -> Bool {
        !selector.isEmpty && !selector.hasPrefix("+js") && !selector.hasPrefix("^")
            && !unsupportedSelectors.contains { selector.contains($0) }
    }

    // MARK: Regras

    private static let resourceTypes: [String: String] = [
        "script": "script", "image": "image", "stylesheet": "style-sheet", "css": "style-sheet",
        "font": "font", "media": "media", "xmlhttprequest": "raw", "xhr": "raw", "websocket": "raw",
        "ping": "raw", "other": "raw", "popup": "popup", "subdocument": "document", "frame": "document"
    ]

    private static func trigger(pattern: Substring, options: [String]) -> [String: Any]? {
        var trigger: [String: Any] = [:]
        var types = Set<String>()
        var excludedTypes = Set<String>()
        var sites: (only: [String], except: [String]) = ([], [])
        var hasDocument = false

        for option in options {
            switch option {
            case "third-party", "3p": trigger["load-type"] = ["third-party"]
            case "~third-party", "1p", "first-party": trigger["load-type"] = ["first-party"]
            case "document", "doc": hasDocument = true
            case "important", "match-case", "all", "object", "~object", "~document": break
            default:
                if option.hasPrefix("domain=") {
                    sites = domains(option.dropFirst(7), separator: "|")
                    // Todos os domínios eram incompatíveis: a regra ficaria ampla demais.
                    if sites.only.isEmpty, sites.except.isEmpty { return nil }
                    if sites.only.isEmpty, option.dropFirst(7).split(separator: "|").contains(where: { !$0.hasPrefix("~") }) {
                        return nil
                    }
                } else if option.hasPrefix("~"), let type = resourceTypes[String(option.dropFirst())] {
                    excludedTypes.insert(type)
                } else if let type = resourceTypes[option] {
                    types.insert(type)
                } else {
                    return nil
                }
            }
        }
        if hasDocument, types.isEmpty { return nil }
        if options.contains("object"), types.isEmpty { return nil }
        if types.isEmpty, !excludedTypes.isEmpty {
            types = Set(resourceTypes.values).subtracting(excludedTypes).subtracting(["popup"])
        }
        if !types.isEmpty { trigger["resource-type"] = types.sorted() }

        // O WebKit não aceita os dois ao mesmo tempo.
        if !sites.only.isEmpty {
            trigger["if-domain"] = sites.only
        } else if !sites.except.isEmpty {
            trigger["unless-domain"] = sites.except
        }

        guard let filter = expression(pattern, allowsAny: !sites.only.isEmpty) else { return nil }
        trigger["url-filter"] = filter
        return trigger
    }

    private static func expression(_ pattern: Substring, allowsAny: Bool) -> String? {
        // Entre barras é expressão regular, com recursos que o WebKit não aceita.
        if pattern.count > 1, pattern.hasPrefix("/"), pattern.hasSuffix("/") { return nil }
        var body = pattern
        var start = ""
        var end = ""
        let isHostOnly = wholeHost(pattern) != nil

        if body.hasPrefix("||") {
            start = "^[^:]+://+([^:/]+\\.)?"
            body = body.dropFirst(2)
        } else if body.hasPrefix("|") {
            start = "^"
            body = body.dropFirst()
        }
        if body.hasSuffix("|") {
            end = "$"
            body = body.dropLast()
        } else if body.hasSuffix("^") {
            end = isHostOnly ? "[:/]" : "([^a-z0-9_.%-].*)?$"
            body = body.dropLast()
        }
        while body.hasPrefix("*") { body = body.dropFirst(); start = "" }
        while body.hasSuffix("*") { body = body.dropLast(); end = "" }
        if body.isEmpty { return allowsAny && start.isEmpty ? ".*" : nil }

        var result = start
        for character in body {
            guard character.isASCII else { return nil }
            switch character {
            case "*": result += ".*"
            case "^": result += "[^a-z0-9_.%-]"
            case ".", "+", "?", "(", ")", "[", "]", "{", "}", "$", "\\": result += "\\\(character)"
            case "|", " ": return nil
            default: result.append(character)
            }
        }
        return result + end
    }

    private static func rule(_ trigger: [String: Any], _ action: String) -> [String: Any] {
        ["trigger": trigger, "action": ["type": action]]
    }

    private static func hide(_ selector: String, _ scope: [String: Any] = [:]) -> [String: Any] {
        let trigger = scope.merging(["url-filter": ".*"]) { old, _ in old }
        return ["trigger": trigger, "action": ["type": "css-display-none", "selector": selector]]
    }

    private static func appendIgnore(_ sites: [String], onlyHiding: Bool, to rules: inout [[String: Any]]) {
        guard !sites.isEmpty else { return }
        var trigger: [String: Any] = ["url-filter": ".*", "if-domain": sites]
        if onlyHiding { trigger["resource-type"] = ["document"] }
        rules.append(rule(trigger, "ignore-previous-rules"))
    }
}
