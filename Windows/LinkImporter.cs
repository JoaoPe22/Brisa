using System.IO;
using System.Text.RegularExpressions;

namespace Brisa;

/// Lê todos os links http e https de um arquivo exportado (texto, HTML, JSON…).
static class LinkImporter
{
    public static List<string> LoadLinks(string file)
    {
        var text = File.ReadAllText(file).Replace("\\/", "/");
        return [.. Regex.Matches(text, @"https?://[^\s""'<>\\)\]]+")
            .Select(m => m.Value.Replace("&amp;", "&"))
            .Where(address => Uri.TryCreate(address, UriKind.Absolute, out _))
            .Distinct()];
    }
}
