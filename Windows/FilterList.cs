using System.Text;

namespace Brisa;

/// O que uma página pede para carregar, nos nomes do Adblock.
[Flags]
enum ResourceKinds
{
    None = 0,
    Script = 1,
    Image = 2,
    Style = 4,
    Font = 8,
    Media = 16,
    /// xhr, fetch, ping e outros.
    Raw = 32,
    /// Quadro dentro da página.
    Frame = 64,
    Popup = 128,
    /// Uma regra sem tipo vale para tudo, menos pop-ups.
    Default = Script | Image | Style | Font | Media | Raw | Frame,
}

/// Entende listas no formato do Adblock/uBlock (EasyList) e responde se um endereço é bloqueado.
/// Fica de fora o mesmo que no Mac: scripts, expressões regulares e :has-text.
class FilterList
{
    class Rule
    {
        public required string Pattern;
        public bool AtHost, AtStart, AtEnd;
        public ResourceKinds Kinds = ResourceKinds.Default;
        public bool? ThirdParty;
        public string[] Only = [], Except = [];
    }

    class Hide
    {
        public required string Selector;
        public string[] Except = [];
    }

    /// Regras separadas por uma palavra que o endereço precisa ter: só poucas são testadas a cada pedido.
    class RuleIndex
    {
        readonly Dictionary<string, List<Rule>> byToken = [];
        readonly List<Rule> others = [];

        public void Add(Rule rule)
        {
            List<Rule>? best = null;
            string? bestToken = null;
            foreach (var token in Tokens(rule))
            {
                byToken.TryGetValue(token, out var bucket);
                if (bestToken != null && (bucket?.Count ?? 0) >= (best?.Count ?? 0)) continue;
                best = bucket;
                bestToken = token;
                if (bucket is null) break;
            }
            if (bestToken is null) others.Add(rule);
            else if (best is null) byToken[bestToken] = [rule];
            else best.Add(rule);
        }

        /// Palavras inteiras do padrão: coladas a um * ou a uma ponta solta, poderiam continuar no endereço.
        static IEnumerable<string> Tokens(Rule rule)
        {
            var text = rule.Pattern;
            for (var i = 0; i < text.Length;)
            {
                if (!IsWord(text[i])) { i++; continue; }
                var start = i;
                while (i < text.Length && IsWord(text[i])) i++;
                var isClosedBefore = start == 0 ? rule.AtHost || rule.AtStart : text[start - 1] != '*';
                var isClosedAfter = i == text.Length ? rule.AtEnd : text[i] != '*';
                if (i - start >= 3 && isClosedBefore && isClosedAfter) yield return text[start..i];
            }
        }

        public bool Any(Request request)
        {
            var lookup = byToken.GetAlternateLookup<ReadOnlySpan<char>>();
            var url = request.Url;
            for (var i = 0; i < url.Length;)
            {
                if (!IsWord(url[i])) { i++; continue; }
                var start = i;
                while (i < url.Length && IsWord(url[i])) i++;
                if (i - start >= 3 && lookup.TryGetValue(url.AsSpan(start, i - start), out var rules) && rules.Exists(request.Matches))
                    return true;
            }
            return others.Exists(request.Matches);
        }

        static bool IsWord(char c) => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '%';
    }

    /// Um pedido da página, com o que as regras perguntam sobre ele.
    class Request(string url, int hostStart, int hostEnd, ResourceKinds kind, string site)
    {
        public string Url => url;
        readonly bool isThirdParty = BaseDomain(url[hostStart..hostEnd]) != BaseDomain(site);

        public bool Matches(Rule rule)
        {
            if ((rule.Kinds & kind) == 0) return false;
            if (rule.ThirdParty is { } third && third != isThirdParty) return false;
            if (rule.Only.Length > 0 && !Covers(rule.Only, site)) return false;
            if (rule.Except.Length > 0 && Covers(rule.Except, site)) return false;

            if (rule.AtStart) return MatchesAt(rule, 0);
            if (!rule.AtHost) return MatchesAt(rule, 0, floats: true);
            // "||" vale no começo do domínio e de cada subdomínio.
            for (var i = hostStart; i < hostEnd; i++)
                if ((i == hostStart || url[i - 1] == '.') && MatchesAt(rule, i)) return true;
            return false;
        }

        bool MatchesAt(Rule rule, int at, bool floats = false)
        {
            var pattern = rule.Pattern;
            int i = at, j = 0, star = floats ? -1 : -2, mark = at;
            while (true)
            {
                if (j == pattern.Length)
                {
                    if (!rule.AtEnd || i == url.Length) return true;
                }
                else if (pattern[j] == '*')
                {
                    star = j++;
                    mark = i;
                    continue;
                }
                else if (i < url.Length && (pattern[j] == '^' ? IsSeparator(url[i]) : pattern[j] == url[i]))
                {
                    i++;
                    j++;
                    continue;
                }
                else if (pattern[j] == '^' && i == url.Length && j == pattern.Length - 1) return true;

                if (star == -2 || mark >= url.Length) return false;
                j = star + 1;
                i = ++mark;
            }
        }

        static bool IsSeparator(char c) => !(char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '%' or '-');
    }

    readonly RuleIndex blocks = new(), allows = new();
    readonly List<Hide> genericHides = [];
    readonly Dictionary<string, List<Hide>> siteHides = [];
    readonly Dictionary<string, List<string>> hideExceptions = [];
    readonly HashSet<string> withoutGeneric = [], withoutHiding = [], withoutBlocking = [];
    readonly Lazy<string> plainCss;
    readonly Lazy<List<Hide>> pickyHides;

    public FilterList()
    {
        plainCss = new(() =>
        {
            var css = new StringBuilder();
            // Agrupar reduz milhares de regras; um seletor inválido só derruba o próprio grupo.
            var plain = genericHides.Where(h => !IsPicky(h) && !h.Selector.Contains(':')).Select(h => h.Selector);
            foreach (var group in plain.Chunk(50)) Append(css, string.Join(",", group));
            foreach (var hide in genericHides.Where(h => !IsPicky(h) && h.Selector.Contains(':'))) Append(css, hide.Selector);
            return css.ToString();
        });
        pickyHides = new(() => genericHides.FindAll(IsPicky));
    }

    /// Vale para todos os sites, menos alguns.
    bool IsPicky(Hide hide) => hide.Except.Length > 0 || hideExceptions.ContainsKey(hide.Selector);

    static void Append(StringBuilder css, string selector) => css.Append(selector).Append("{display:none!important}\n");

    // MARK: Consultas

    public bool Blocks(string address, ResourceKinds kind, string site)
    {
        if (Covers(withoutBlocking, site)) return false;
        var url = address.ToLowerInvariant();
        var hostStart = url.IndexOf("://", StringComparison.Ordinal) + 3;
        if (hostStart < 3) return false;
        var hostEnd = url.IndexOfAny([':', '/', '?', '#'], hostStart);
        if (hostEnd < 0) hostEnd = url.Length;
        var request = new Request(url, hostStart, hostEnd, kind, site);
        return blocks.Any(request) && !allows.Any(request);
    }

    /// Estilo que esconde os espaços de anúncio deste site.
    public string Css(string site)
    {
        if (Covers(withoutHiding, site) || Covers(withoutBlocking, site)) return "";
        var css = new StringBuilder();
        if (!Covers(withoutGeneric, site))
        {
            css.Append(plainCss.Value);
            foreach (var hide in pickyHides.Value) AppendFor(site, hide, css);
        }
        foreach (var domain in Suffixes(site))
            if (siteHides.TryGetValue(domain, out var hides))
                foreach (var hide in hides) AppendFor(site, hide, css);
        return css.ToString();
    }

    void AppendFor(string site, Hide hide, StringBuilder css)
    {
        if (Covers(hide.Except, site)) return;
        if (hideExceptions.TryGetValue(hide.Selector, out var sites) && Covers(sites, site)) return;
        Append(css, hide.Selector);
    }

    // MARK: Partes de uma linha

    public void Add(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            if (line.Length == 0 || line[0] is '!' or '[') continue;
            if (line.IndexOf("#@#", StringComparison.Ordinal) is >= 0 and var exception)
            {
                var selector = line[(exception + 3)..];
                if (!hideExceptions.TryGetValue(selector, out var sites)) hideExceptions[selector] = sites = [];
                sites.AddRange(Domains(line[..exception], ',').Only);
            }
            else if (line.IndexOf("##", StringComparison.Ordinal) is >= 0 and var mark)
            {
                AddHide(line[..mark], line[(mark + 2)..]);
            }
            else if (!line.Contains("#?#") && !line.Contains("#$#"))
            {
                AddRule(line);
            }
        }
    }

    void AddHide(string scope, string selector)
    {
        var (only, except) = Domains(scope, ',');
        if (!IsSupported(selector) || (scope.Length > 0 && only.Length == 0 && except.Length == 0)) return;
        var hide = new Hide { Selector = selector, Except = except };
        if (only.Length == 0) genericHides.Add(hide);
        foreach (var domain in only)
        {
            if (!siteHides.TryGetValue(domain, out var hides)) siteHides[domain] = hides = [];
            hides.Add(hide);
        }
    }

    void AddRule(string line)
    {
        var isException = line.StartsWith("@@");
        var pattern = isException ? line[2..] : line;
        string[] options = [];
        var dollar = pattern.LastIndexOf('$');
        if (dollar >= 0 && dollar + 1 < pattern.Length && (char.IsLetter(pattern[dollar + 1]) || pattern[dollar + 1] == '~'))
        {
            options = pattern[(dollar + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries);
            pattern = pattern[..dollar];
        }

        if (isException && WholeHost(pattern) is { } host)
        {
            if (options.Any(o => o is "generichide" or "ghide")) { withoutGeneric.Add(host); return; }
            if (options.Any(o => o is "elemhide" or "ehide")) { withoutHiding.Add(host); return; }
            if (options.Any(o => o is "document" or "doc")) { withoutBlocking.Add(host); return; }
        }
        if (MakeRule(pattern, options) is { } rule) (isException ? allows : blocks).Add(rule);
    }

    static Rule? MakeRule(string pattern, string[] options)
    {
        ResourceKinds kinds = 0, excluded = 0;
        bool? thirdParty = null;
        string[] only = [], except = [];
        foreach (var option in options)
        {
            switch (option)
            {
                case "third-party" or "3p": thirdParty = true; break;
                case "~third-party" or "1p" or "first-party": thirdParty = false; break;
                case "important" or "match-case" or "all" or "~object" or "~document": break;
                case "document" or "doc" or "object": break; // Conferido abaixo: sozinhos, a regra não serve.
                default:
                    if (option.StartsWith("domain="))
                    {
                        (only, except) = Domains(option[7..], '|');
                        // Todos os domínios eram incompatíveis: a regra ficaria ampla demais.
                        if (only.Length == 0 && (except.Length == 0 || option[7..].Split('|').Any(d => !d.StartsWith('~')))) return null;
                    }
                    else if (option.StartsWith('~') && KindOf(option[1..]) is { } not) excluded |= not;
                    else if (KindOf(option) is { } kind) kinds |= kind;
                    else return null;
                    break;
            }
        }
        if (kinds == 0 && options.Any(o => o is "document" or "doc" or "object")) return null;
        if (kinds == 0) kinds = ResourceKinds.Default & ~excluded;

        // Entre barras é expressão regular.
        if (pattern.Length > 1 && pattern[0] == '/' && pattern[^1] == '/') return null;
        bool atHost = false, atStart = false, atEnd = false;
        if (pattern.StartsWith("||")) { atHost = true; pattern = pattern[2..]; }
        else if (pattern.StartsWith('|')) { atStart = true; pattern = pattern[1..]; }
        if (pattern.EndsWith('|')) { atEnd = true; pattern = pattern[..^1]; }
        if (pattern.StartsWith('*')) { atHost = atStart = false; pattern = pattern.TrimStart('*'); }
        if (pattern.EndsWith('*')) { atEnd = false; pattern = pattern.TrimEnd('*'); }
        if (pattern.Length == 0 && only.Length == 0) return null;
        if (pattern.Any(c => !char.IsAscii(c) || c is '|' or ' ')) return null;

        return new Rule
        {
            Pattern = pattern.ToLowerInvariant(), AtHost = atHost, AtStart = atStart, AtEnd = atEnd,
            Kinds = kinds, ThirdParty = thirdParty, Only = only, Except = except,
        };
    }

    static ResourceKinds? KindOf(string option) => option switch
    {
        "script" => ResourceKinds.Script,
        "image" => ResourceKinds.Image,
        "stylesheet" or "css" => ResourceKinds.Style,
        "font" => ResourceKinds.Font,
        "media" => ResourceKinds.Media,
        "xmlhttprequest" or "xhr" or "websocket" or "ping" or "other" => ResourceKinds.Raw,
        "subdocument" or "frame" => ResourceKinds.Frame,
        "popup" => ResourceKinds.Popup,
        _ => null,
    };

    static (string[] Only, string[] Except) Domains(string text, char separator)
    {
        List<string> only = [], except = [];
        foreach (var item in text.Split(separator, StringSplitOptions.RemoveEmptyEntries))
        {
            var isExcluded = item[0] == '~';
            var name = (isExcluded ? item[1..] : item).ToLowerInvariant();
            // "google.*" e expressões regulares ficam de fora, como no Mac.
            if (IsHost(name)) (isExcluded ? except : only).Add(name);
        }
        return ([.. only], [.. except]);
    }

    /// "||site.com^" → "site.com"
    static string? WholeHost(string pattern)
    {
        if (!pattern.StartsWith("||")) return null;
        var host = pattern[2..].TrimEnd('^').ToLowerInvariant();
        return IsHost(host) ? host : null;
    }

    static bool IsHost(string name) =>
        name.Length > 0 && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '.' or '-' or '_');

    static readonly string[] UnsupportedSelectors =
    [
        ":has-text(", ":-abp-", ":style(", ":remove", ":matches-", ":upward(", ":xpath(",
        ":min-text", ":others(", ":watch-attr", ":contains("
    ];

    static bool IsSupported(string selector) =>
        selector.Length > 0 && !selector.StartsWith("+js") && selector[0] != '^' && !selector.Contains('{')
        && !UnsupportedSelectors.Any(selector.Contains);

    // MARK: Domínios

    /// "a.b.com" → "a.b.com", "b.com", "com"
    static IEnumerable<string> Suffixes(string host)
    {
        for (var rest = host; rest.Length > 0;)
        {
            yield return rest;
            var dot = rest.IndexOf('.');
            rest = dot < 0 ? "" : rest[(dot + 1)..];
        }
    }

    static bool Covers(ICollection<string> domains, string host) => domains.Count > 0 && Suffixes(host).Any(domains.Contains);

    /// ponytail: heurística para "com.br", "co.uk"…; a Public Suffix List inteira só mudaria casos raros.
    static string BaseDomain(string host)
    {
        var labels = host.Split('.');
        var size = labels.Length >= 3 && labels[^1].Length == 2 && labels[^2].Length <= 3 ? 3 : 2;
        return labels.Length <= size ? host : string.Join('.', labels[^size..]);
    }

    /// Roda ao abrir, só na versão de depuração: para o app se a regra quebrar.
    [System.Diagnostics.Conditional("DEBUG")]
    public static void Check()
    {
        var list = new FilterList();
        list.Add([
            "||ads.com^$third-party", "/banner/*/img^", "|http://exato.com/x|", "||so.com^$script,domain=a.com|~b.a.com",
            "@@||ads.com/livre^", "@@||livre.com^$document", "&ad_box=", "||pop.com^$popup",
            "##.anuncio", "~c.com##.menosc", "d.com##.sod", "d.com#@#.anuncio",
        ]);
        void Assert(bool ok, string what) => System.Diagnostics.Debug.Assert(ok, "FilterList: " + what);
        Assert(list.Blocks("https://x.ads.com/a.js", ResourceKinds.Script, "site.com"), "subdomínio de terceiros");
        Assert(!list.Blocks("https://ads.com/a.js", ResourceKinds.Script, "www.ads.com"), "mesmo site");
        Assert(!list.Blocks("https://bads.com/a.js", ResourceKinds.Script, "site.com"), "fim parecido");
        Assert(!list.Blocks("https://ads.com/livre/a.js", ResourceKinds.Script, "site.com"), "exceção");
        Assert(!list.Blocks("https://ads.com/a.js", ResourceKinds.Script, "www.livre.com"), "página liberada");
        Assert(list.Blocks("https://z.com/banner/1/img?x", ResourceKinds.Image, "z.com"), "curinga");
        Assert(list.Blocks("http://exato.com/x", ResourceKinds.Image, "z.com"), "exato");
        Assert(!list.Blocks("http://exato.com/xy", ResourceKinds.Image, "z.com"), "exato, com sobra");
        Assert(list.Blocks("https://so.com/a", ResourceKinds.Script, "a.com"), "domain=");
        Assert(!list.Blocks("https://so.com/a", ResourceKinds.Script, "b.a.com"), "domain=~");
        Assert(!list.Blocks("https://so.com/a", ResourceKinds.Image, "a.com"), "tipo");
        Assert(list.Blocks("https://z.com/?a=1&ad_box=2", ResourceKinds.Raw, "z.com"), "trecho solto");
        Assert(list.Blocks("https://pop.com/", ResourceKinds.Popup, "z.com"), "pop-up");
        Assert(!list.Blocks("https://ads.com/", ResourceKinds.Popup, "z.com"), "pop-up sem regra");
        Assert(list.Css("z.com").Contains(".anuncio") && !list.Css("d.com").Contains(".anuncio"), "exceção de estilo");
        Assert(list.Css("w.d.com").Contains(".sod") && !list.Css("z.com").Contains(".sod"), "estilo de um site");
        Assert(list.Css("z.com").Contains(".menosc") && !list.Css("c.com").Contains(".menosc"), "estilo menos um site");
    }
}
