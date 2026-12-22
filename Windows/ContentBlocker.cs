using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace Brisa;

/// Bloqueia rastreadores e anúncios. Uma lista mínima vem no app; as completas
/// (EasyList e EasyPrivacy, as mesmas do uBlock) são baixadas toda semana.
class ContentBlocker(Preferences prefs)
{
    static readonly (string Name, string Url)[] Sources =
    [
        ("easylist.txt", "https://easylist.to/easylist/easylist.txt"),
        ("easyprivacy.txt", "https://easylist.to/easylist/easyprivacy.txt"),
    ];
    static readonly string ListFolder = Path.Combine(Storage.Folder, "Listas");
    static readonly TimeSpan UpdateInterval = TimeSpan.FromDays(7);
    static readonly HttpClient Http = new(new HttpClientHandler { UseCookies = false });

    static readonly string[] Domains =
    [
        "doubleclick.net", "googlesyndication.com", "googleadservices.com",
        "google-analytics.com", "googletagmanager.com", "googletagservices.com",
        "adservice.google.com", "connect.facebook.net", "scorecardresearch.com",
        "criteo.com", "criteo.net", "taboola.com", "outbrain.com", "adnxs.com",
        "rubiconproject.com", "pubmatic.com", "openx.net", "casalemedia.com",
        "amazon-adsystem.com", "adsrvr.org", "hotjar.com", "clarity.ms",
        "quantserve.com", "quantcount.com", "moatads.com", "smartadserver.com",
        "teads.tv", "bat.bing.com", "analytics.tiktok.com", "mgid.com",
        "onesignal.com", "navdmp.com", "tailtarget.com"
    ];

    /// O que o motor avisa antes de carregar, e como as listas chamam.
    static readonly Dictionary<CoreWebView2WebResourceContext, ResourceKinds> Kinds = new()
    {
        [CoreWebView2WebResourceContext.Script] = ResourceKinds.Script,
        [CoreWebView2WebResourceContext.Image] = ResourceKinds.Image,
        [CoreWebView2WebResourceContext.Stylesheet] = ResourceKinds.Style,
        [CoreWebView2WebResourceContext.Font] = ResourceKinds.Font,
        [CoreWebView2WebResourceContext.Media] = ResourceKinds.Media,
        [CoreWebView2WebResourceContext.XmlHttpRequest] = ResourceKinds.Raw,
        [CoreWebView2WebResourceContext.Fetch] = ResourceKinds.Raw,
        [CoreWebView2WebResourceContext.Ping] = ResourceKinds.Raw,
        [CoreWebView2WebResourceContext.Other] = ResourceKinds.Raw,
        [CoreWebView2WebResourceContext.Document] = ResourceKinds.Frame,
    };

    FilterList list = new();
    bool isUpdating;
    /// Exceções feitas na navegação anônima: ficam só na memória e somem quando ela fecha.
    readonly HashSet<string> privateAllowedHosts = [];
    /// As páginas com a conferência ligada. Não as segura na memória.
    readonly ConditionalWeakTable<CoreWebView2, object> filtered = [];

    public bool IsAllowed(string? host, bool isPrivate) =>
        host != null && (prefs.BlockerAllowedHosts.Contains(host) || (isPrivate && privateAllowedHosts.Contains(host)));

    /// No anônimo, nunca grava um site novo no disco; só tira um que já estava lá.
    public void ToggleAllowed(string host, bool isPrivate)
    {
        if (!prefs.BlockerAllowedHosts.Remove(host))
        {
            if (!isPrivate) prefs.BlockerAllowedHosts.Add(host);
            else if (!privateAllowedHosts.Remove(host)) privateAllowedHosts.Add(host);
        }
        prefs.Save();
    }

    public void ForgetPrivate() => privateAllowedHosts.Clear();

    // MARK: Listas

    public async Task Prepare() => list = await Task.Run(() =>
    {
        var fresh = new FilterList();
        fresh.Add(Domains.Select(d => $"||{d}^$third-party"));
        foreach (var (name, _) in Sources)
        {
            var file = Path.Combine(ListFolder, name);
            if (File.Exists(file)) fresh.Add(File.ReadLines(file));
        }
        return fresh;
    });

    /// Baixa as listas vencidas e, se algo mudou, passa a usá-las.
    public async Task UpdateIfNeeded()
    {
        if (!prefs.BlockerEnabled || isUpdating) return;
        isUpdating = true;
        var changed = false;
        foreach (var (name, url) in Sources)
        {
            var file = Path.Combine(ListFolder, name);
            if (File.Exists(file) && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < UpdateInterval) continue;
            try
            {
                var text = await Http.GetStringAsync(url);
                if (!text.StartsWith("[Adblock")) continue;
                Directory.CreateDirectory(ListFolder);
                await File.WriteAllTextAsync(file + ".tmp", text);
                File.Move(file + ".tmp", file, overwrite: true);
                changed = true;
            }
            catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException)
            {
                Debug.WriteLine($"Brisa: lista {name} não baixou: {e.Message}");
            }
        }
        if (changed) await Prepare();
        isUpdating = false;
    }

    // MARK: Páginas

    /// Liga ou desliga a conferência dos pedidos de uma página. Desligada, ela não custa nada.
    public void Apply(CoreWebView2 core)
    {
        // Tirar um filtro que não foi posto é erro, e pôr duas vezes o repete.
        if (prefs.BlockerEnabled == filtered.TryGetValue(core, out _)) return;
        foreach (var context in Kinds.Keys)
        {
            if (prefs.BlockerEnabled)
                core.AddWebResourceRequestedFilter("*", context, CoreWebView2WebResourceRequestSourceKinds.All);
            else
                core.RemoveWebResourceRequestedFilter("*", context, CoreWebView2WebResourceRequestSourceKinds.All);
        }
        if (prefs.BlockerEnabled) filtered.Add(core, core);
        else filtered.Remove(core);
    }

    public void Filter(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e, Tab tab, bool isPrivate)
    {
        var url = e.Request.Uri;
        // Um endereço aberto pela pessoa nunca é bloqueado, só o que as páginas carregam.
        if (e.ResourceContext == CoreWebView2WebResourceContext.Document && url == tab.PendingUrl) return;
        if (!prefs.BlockerEnabled || tab.Host is not { } site || IsAllowed(site, isPrivate)) return;
        if (Kinds.TryGetValue(e.ResourceContext, out var kind) && list.Blocks(url, kind, site.ToLowerInvariant()))
            e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Blocked", "");
    }

    public bool BlocksPopup(string url, Tab opener, bool isPrivate) =>
        prefs.BlockerEnabled && opener.Host is { } site && !IsAllowed(site, isPrivate)
        && list.Blocks(url, ResourceKinds.Popup, site.ToLowerInvariant());

    /// Esconde os espaços que os anúncios deixariam na página.
    public void HideAds(CoreWebView2 core, Tab tab, bool isPrivate)
    {
        if (!prefs.BlockerEnabled || Tab.HostOf(core.Source) is not { } site || IsAllowed(site, isPrivate)) return;
        var css = list.Css(site.ToLowerInvariant());
        if (css.Length == 0) return;
        _ = core.ExecuteScriptAsync(
            $"(()=>{{const s=new CSSStyleSheet();s.replaceSync({JsonSerializer.Serialize(css)});"
            + "document.adoptedStyleSheets=[...document.adoptedStyleSheets,s]})()");
    }
}
