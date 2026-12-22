using System.Diagnostics;

namespace Brisa;

/// Decide se o que foi digitado é um endereço ou uma pesquisa. Mesma regra do AddressParser.swift.
static class AddressParser
{
    /// O buscador escolhido nos Ajustes.
    public static SearchEngine Engine { get; set; }

    static string SearchBase => Engine == SearchEngine.DuckDuckGo
        ? "https://duckduckgo.com/?q="
        : "https://www.google.com/search?q=";

    static readonly string[] Schemes = ["http://", "https://", "file://", "about:"];

    /// Terminações que parecem domínio mas quase sempre são pesquisa ("node.js").
    static readonly HashSet<string> FileExtensions =
    [
        "js", "ts", "jsx", "tsx", "json", "html", "css", "php", "sql", "txt", "pdf",
        "xml", "exe", "dll", "csv", "docx", "xlsx"
    ];

    public static string? Url(string input)
    {
        var text = input.Trim();
        if (text.Length == 0) return null;

        if (Schemes.Any(s => text.StartsWith(s, StringComparison.OrdinalIgnoreCase)))
            return Uri.TryCreate(text, UriKind.Absolute, out var typed) ? typed.AbsoluteUri : Search(text);
        if (SchemeForBareAddress(text) is { } scheme && Uri.TryCreate(scheme + text, UriKind.Absolute, out var url))
            return url.AbsoluteUri;
        return Search(text);
    }

    // EscapeDataString codifica "+" (%2B), que os buscadores leriam como espaço ("c++").
    static string Search(string query) => SearchBase + Uri.EscapeDataString(query);

    static string? SchemeForBareAddress(string text)
    {
        if (text.Any(char.IsWhiteSpace) || text.Contains('@')) return null;

        var end = text.IndexOfAny(['/', '?', '#']);
        if (end < 0) end = text.Length;
        var authority = text[..end].Split(':');
        if (authority.Length > 2) return null;
        if (authority.Length == 2 && !(int.TryParse(authority[1], out var port) && port is >= 1 and <= 65535)) return null;

        var host = authority[0].ToLowerInvariant();
        if (host == "localhost" || host.EndsWith(".localhost") || host.EndsWith(".local") || host.EndsWith(".test"))
            return "http://";

        var labels = host.Split('.');
        if (labels.Length < 2 || labels.Any(l => l.Length == 0)) return null;
        if (labels.Length == 4 && labels.All(l => byte.TryParse(l, out _))) return "http://";

        var tld = labels[^1];
        if (tld.Length < 2 || !tld.All(char.IsLetter)) return null;
        var isOnlyHost = end == text.Length && authority.Length == 1;
        if (isOnlyHost && labels.Length == 2 && FileExtensions.Contains(tld)) return null;
        return "https://";
    }

    /// Roda ao abrir, só na versão de depuração: para o app se a regra quebrar.
    [Conditional("DEBUG")]
    public static void Check()
    {
        Debug.Assert(Url("brisa.dev") == "https://brisa.dev/");
        Debug.Assert(Url("localhost:3000") == "http://localhost:3000/");
        Debug.Assert(Url("192.168.0.1") == "http://192.168.0.1/");
        Debug.Assert(Url("http://exemplo.com/a b") == "http://exemplo.com/a%20b");
        Debug.Assert(Url("node.js") == SearchBase + "node.js");
        Debug.Assert(Url("c++") == SearchBase + "c%2B%2B");
        Debug.Assert(Url("joao@exemplo.com") == SearchBase + "joao%40exemplo.com");
        Debug.Assert(Url("   ") is null);
    }
}
