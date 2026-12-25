using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Brisa;

/// Extensão instalada, como fica salva em extensoes.json.
class InstalledExtension
{
    /// Pasta dentro de Extensoes\.
    public string Folder { get; set; } = "";
    /// Identidade dada pelo motor: aparece nos endereços chrome-extension://.
    public string EngineId { get; set; } = "";
    public bool IsEnabled { get; set; } = true;

    [JsonIgnore] public ExtensionInfo? Info { get; set; }
    /// Por que ela não abriu.
    [JsonIgnore] public string? Problem { get; set; }

    public string AddressOf(string page) => $"chrome-extension://{EngineId}/{page.TrimStart('/')}";
}

/// O que interessa do manifest.json.
class ExtensionInfo
{
    public string Name = "Extensão", Version = "";
    public string? PopupPage, OptionsPage;
    public BitmapSource? Icon;
    public List<string> Permissions = [], Sites = [];

    public static ExtensionInfo Read(string folder)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")),
            new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var root = json.RootElement;
        var info = new ExtensionInfo { Version = Text(root, "version") ?? "" };
        info.Name = Translate(folder, Text(root, "name") ?? info.Name, Text(root, "default_locale"));

        foreach (var key in new[] { "action", "browser_action", "page_action" })
            if (Child(root, key) is { } action) info.PopupPage ??= Text(action, "default_popup");
        info.OptionsPage = (Child(root, "options_ui") is { } options ? Text(options, "page") : null) ?? Text(root, "options_page");
        // Um texto vazio quer dizer que não há página.
        if (info.PopupPage == "") info.PopupPage = null;
        if (info.OptionsPage == "") info.OptionsPage = null;

        foreach (var wish in Texts(root, "permissions"))
            (IsSite(wish) ? info.Sites : info.Permissions).Add(wish);
        info.Sites.AddRange(Texts(root, "host_permissions"));
        if (Child(root, "content_scripts") is { ValueKind: JsonValueKind.Array } scripts)
            foreach (var script in scripts.EnumerateArray()) info.Sites.AddRange(Texts(script, "matches"));

        if (Child(root, "icons") is { ValueKind: JsonValueKind.Object } icons)
        {
            var best = icons.EnumerateObject().Where(i => i.Value.ValueKind == JsonValueKind.String)
                .OrderByDescending(i => int.TryParse(i.Name, out var size) ? size : 0).FirstOrDefault();
            if (best.Value.ValueKind == JsonValueKind.String) info.Icon = ReadIcon(folder, best.Value.GetString()!);
        }
        return info;
    }

    static bool IsSite(string wish) => wish == "<all_urls>" || wish.Contains("://");

    static BitmapSource? ReadIcon(string folder, string path)
    {
        var file = FileInside(folder, path.TrimStart('/', '\\'));
        return file != null && File.Exists(file) ? Images.Decode(File.ReadAllBytes(file), 48) : null;
    }

    /// O caminho vem da extensão: não pode sair da pasta dela. Um de rede (\\servidor) seria pior:
    /// só de procurar o arquivo, o Windows mandaria as credenciais da pessoa a esse servidor.
    static string? FileInside(string folder, params string[] parts)
    {
        var file = Path.GetFullPath(Path.Combine([folder, .. parts]));
        return file.StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? file : null;
    }

    /// "__MSG_appName__" → o texto no idioma da pessoa ou no padrão da extensão.
    static string Translate(string folder, string text, string? fallback)
    {
        if (!text.StartsWith("__MSG_") || !text.EndsWith("__")) return text;
        var key = text[6..^2];
        var culture = CultureInfo.CurrentUICulture;
        foreach (var locale in new[] { culture.Name.Replace('-', '_'), culture.TwoLetterISOLanguageName, fallback, "en" })
        {
            var file = FileInside(folder, "_locales", locale ?? "en", "messages.json");
            if (file is null || !File.Exists(file)) continue;
            using var json = JsonDocument.Parse(File.ReadAllText(file),
                new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            foreach (var entry in json.RootElement.EnumerateObject())
                if (entry.Name.Equals(key, StringComparison.OrdinalIgnoreCase) && Text(entry.Value, "message") is { } message) return message;
        }
        return "Extensão";
    }

    static JsonElement? Child(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : null;

    static string? Text(JsonElement element, string name) =>
        Child(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    static IEnumerable<string> Texts(JsonElement element, string name) =>
        Child(element, name) is { ValueKind: JsonValueKind.Array } list
            ? [.. list.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()!)]
            : [];
}

/// Extensões no formato do Chrome (manifest.json), rodando pelo motor do Edge. O anônimo fica de fora.
/// O WebView2 instala e roda, mas não mostra os botões delas: isso é feito aqui.
class ExtensionManager
{
    const string FileName = "extensoes.json";
    static readonly string Root = Path.Combine(Storage.Folder, "Extensoes");
    static readonly HttpClient Http = new(new HttpClientHandler { UseCookies = false });

    readonly BrowserStore store;
    /// Perfis do motor que já receberam as extensões, desde que ele abriu.
    readonly Dictionary<string, Task> prepared = [];

    public List<InstalledExtension> Installed { get; }
    public bool IsInstalling { get; private set; }
    public event Action? Changed;

    public ExtensionManager(BrowserStore store)
    {
        this.store = store;
        Installed = Storage.Load<List<InstalledExtension>>(FileName) ?? [];
        foreach (var item in Installed)
        {
            try
            {
                item.Info = ExtensionInfo.Read(PathOf(item));
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                item.Problem = "Os arquivos da extensão sumiram ou estão danificados.";
            }
        }
    }

    static string PathOf(InstalledExtension item) => Path.Combine(Root, item.Folder);

    void Save()
    {
        Storage.Save(Installed, FileName);
        Changed?.Invoke();
        store.Refresh();
    }

    // MARK: Motor

    /// Deixa o perfil com as extensões daqui. Só a primeira página de cada perfil espera por isso.
    public Task Prepare(CoreWebView2Profile profile)
    {
        if (Installed.Count == 0) return Task.CompletedTask;
        if (!prepared.TryGetValue(profile.ProfileName, out var task)) prepared[profile.ProfileName] = task = Sync(profile);
        return task;
    }

    /// O motor fechou: na próxima vez, confere tudo de novo.
    public void Forget() => prepared.Clear();

    async Task Sync(CoreWebView2Profile profile)
    {
        try
        {
            var present = await profile.GetBrowserExtensionsAsync();
            foreach (var item in Installed.Where(i => i.Info != null).ToList())
            {
                try
                {
                    var running = present.FirstOrDefault(e => e.Id == item.EngineId);
                    if (running is null && item.IsEnabled)
                    {
                        running = await profile.AddBrowserExtensionAsync(PathOf(item));
                        if (item.EngineId != running.Id)
                        {
                            item.EngineId = running.Id;
                            Storage.Save(Installed, FileName);
                        }
                    }
                    if (running != null && running.IsEnabled != item.IsEnabled) await running.EnableAsync(item.IsEnabled);
                    item.Problem = null;
                }
                catch (Exception e) when (IsEngineError(e))
                {
                    item.Problem = e.Message;
                }
            }
        }
        catch (Exception e) when (IsEngineError(e))
        {
            // O perfil fechou no meio: a próxima página tenta de novo.
            prepared.Remove(profile.ProfileName);
        }
    }

    static bool IsEngineError(Exception e) => e is COMException or InvalidOperationException or ArgumentException
        or IOException or UnauthorizedAccessException or NotImplementedException;

    async Task SyncOpenProfiles()
    {
        prepared.Clear();
        foreach (var profile in store.LiveProfiles) await Prepare(profile);
        Save();
    }

    // MARK: Instalar e remover

    /// Endereço da extensão na Chrome Web Store, ou só a id dela.
    public async Task InstallFromStore(string input)
    {
        var id = input.Split('/', '?', '#', '&', '=').FirstOrDefault(p => p.Length == 32 && p.All(c => c is >= 'a' and <= 'p'));
        if (id is null)
        {
            Dialogs.Show("Endereço não reconhecido",
                "Cole o link da página da extensão, como chromewebstore.google.com/detail/nome/abcd…");
            return;
        }
        SetInstalling(true);
        var file = Path.GetTempFileName();
        try
        {
            var data = await Http.GetByteArrayAsync("https://clients2.google.com/service/update2/crx?response=redirect"
                + $"&prodversion=140.0&acceptformat=crx3&x=id%3D{id}%26uc");
            await File.WriteAllBytesAsync(file, data);
            await Install(file, id);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            Dialogs.Show("Não foi possível baixar a extensão", e.Message);
        }
        finally
        {
            File.Delete(file);
            SetInstalling(false);
        }
    }

    void SetInstalling(bool isOn)
    {
        IsInstalling = isOn;
        Changed?.Invoke();
    }

    /// Pasta com manifest.json, .zip ou .crx. `storeId` é a extensão que se esperava receber da loja.
    public async Task Install(string source, string? storeId = null)
    {
        var item = new InstalledExtension { Folder = Guid.NewGuid().ToString("N") };
        var folder = PathOf(item);
        try
        {
            if (Directory.Exists(source)) CopyFolder(source, folder);
            else
            {
                using var zip = new ZipArchive(new MemoryStream(Crx.Zip(await File.ReadAllBytesAsync(source), storeId)));
                zip.ExtractToDirectory(folder);
            }
            // Assinatura da loja: o motor recusa pastas que começam com _, menos _locales.
            if (Directory.Exists(Path.Combine(folder, "_metadata"))) Directory.Delete(Path.Combine(folder, "_metadata"), recursive: true);
            item.Info = ExtensionInfo.Read(folder);
            if (!Confirm(item.Info))
            {
                DeleteFolder(folder);
                return;
            }
            Installed.Add(item);
            await SyncOpenProfiles();
            if (item.Problem is { } problem) throw new InvalidDataException(problem);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            Installed.Remove(item);
            DeleteFolder(folder);
            Save();
            Dialogs.Show("Não foi possível adicionar a extensão",
                e is FileNotFoundException ? "Não há um manifest.json nesse lugar." : e.Message);
        }
    }

    static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        foreach (var folder in Directory.GetDirectories(from)) CopyFolder(folder, Path.Combine(to, Path.GetFileName(folder)));
    }

    static void DeleteFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"Brisa: pasta de extensão não apagada: {e.Message}");
        }
    }

    public async Task Remove(InstalledExtension item)
    {
        Installed.Remove(item);
        // Nos perfis fechados, o motor a tira sozinho ao não achar mais a pasta.
        foreach (var profile in store.LiveProfiles)
        {
            try
            {
                foreach (var running in await profile.GetBrowserExtensionsAsync())
                    if (running.Id == item.EngineId) await running.RemoveAsync();
            }
            catch (Exception e) when (IsEngineError(e))
            {
                System.Diagnostics.Debug.WriteLine($"Brisa: extensão não removida: {e.Message}");
            }
        }
        DeleteFolder(PathOf(item));
        Save();
    }

    public async Task SetEnabled(InstalledExtension item, bool isOn)
    {
        item.IsEnabled = isOn;
        await SyncOpenProfiles();
    }

    // MARK: Permissões

    static readonly Dictionary<string, string> PermissionNames = new()
    {
        ["tabs"] = "Ver as abas abertas e os endereços delas",
        ["cookies"] = "Ler e mudar cookies",
        ["webNavigation"] = "Saber quais páginas você abre",
        ["webRequest"] = "Ver o tráfego dos sites",
        ["declarativeNetRequest"] = "Bloquear ou mudar o conteúdo das páginas",
        ["declarativeNetRequestWithHostAccess"] = "Bloquear ou mudar o conteúdo das páginas",
        ["nativeMessaging"] = "Conversar com outros apps do computador",
        ["clipboardWrite"] = "Escrever na área de transferência",
        ["clipboardRead"] = "Ler a área de transferência",
        ["history"] = "Ler e mudar o histórico",
        ["debugger"] = "Controlar por completo as páginas abertas",
        ["proxy"] = "Desviar o tráfego dos sites por outro servidor",
        ["downloads"] = "Baixar arquivos e ver os downloads",
        ["management"] = "Ver e desligar outras extensões",
        ["privacy"] = "Mudar ajustes de privacidade do motor",
        ["bookmarks"] = "Ler e mudar os favoritos",
        ["geolocation"] = "Saber onde você está",
        ["desktopCapture"] = "Capturar a tela",
        ["tabCapture"] = "Capturar o conteúdo das abas",
    };

    static bool Confirm(ExtensionInfo info)
    {
        var lines = info.Permissions.Where(PermissionNames.ContainsKey).Select(p => PermissionNames[p]).ToList();
        if (Describe(info.Sites) is { } sites) lines.Insert(0, sites);
        // Sem uma explicação pronta, mostra o nome técnico: nada do que ela pede pode ficar de fora.
        var others = info.Permissions.Where(p => !PermissionNames.ContainsKey(p)).Distinct().Order().ToList();
        if (others.Count > 0) lines.Add("Outras permissões: " + string.Join(", ", others));
        var message = lines.Count == 0
            ? "Ela não pede nenhuma permissão especial."
            : "Ela poderá:\n" + string.Join("\n", lines.Distinct().Select(l => $"• {l}"));
        return Dialogs.Confirm($"Adicionar “{info.Name}”?", message, "Adicionar extensão");
    }

    static string? Describe(List<string> sites)
    {
        var hosts = sites.Select(s => s == "<all_urls>" ? "*"
            : s.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ? "arquivos deste computador"
            : s.Split("://")[^1].Split('/')[0]).Distinct().Order().ToList();
        if (hosts.Count == 0) return null;
        if (hosts.Contains("*")) return "Ler e mudar seus dados em todos os sites";
        var more = hosts.Count > 5 ? $" e mais {hosts.Count - 5}" : "";
        return "Ler e mudar seus dados em " + string.Join(", ", hosts.Take(5)) + more;
    }

    // MARK: Botões

    /// `window` é a janela em que a pessoa clicou.
    public static void OpenOptions(InstalledExtension item, BrowserStore window)
    {
        if (item.Info?.OptionsPage is not { } page) return;
        // No anônimo as extensões não existem: abre no primeiro perfil comum.
        if (window.CurrentSpace.IsPrivate) window.SelectSpace(window.Spaces.First(s => !s.IsPrivate));
        window.NewTab(item.AddressOf(page));
    }

    public static void OpenPopup(InstalledExtension item, BrowserStore window, Space space, FrameworkElement anchor)
    {
        if (item.Info?.PopupPage is { } page) new ExtensionPopup(window, item.AddressOf(page), space, anchor).Show();
    }
}

/// O popup de uma extensão, embaixo do botão dela. Fecha ao clicar fora.
class ExtensionPopup : Window
{
    readonly WebView2 view = new();
    bool isClosing;

    public ExtensionPopup(BrowserStore store, string address, Space space, FrameworkElement anchor)
    {
        Owner = GetWindow(anchor);
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Width = 260;
        Height = 120;
        var corner = Native.ScreenPoint(anchor, new(anchor.ActualWidth, anchor.ActualHeight + 4));
        Top = corner.Y;
        SizeChanged += (_, _) => Left = Math.Max(0, corner.X - ActualWidth);
        Left = corner.X - Width;
        Content = view;
        Deactivated += (_, _) => { if (!isClosing) Close(); };
        Closing += (_, _) => isClosing = true;
        Closed += (_, _) => view.Dispose();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Loaded += async (_, _) => await Open(store, address, space);
    }

    async Task Open(BrowserStore store, string address, Space space)
    {
        try
        {
            await store.CreateEngine(view, space);
            if (isClosing) return;
            var core = view.CoreWebView2;
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                // Abrir em aba é um carregamento feito pelo app, sem as travas do motor: só sites e páginas de extensão.
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "chrome-extension")
                    store.NewTab(e.Uri);
            };
            core.Navigate(address);
            view.Focus();
            // O popup do Chrome tem o tamanho do conteúdo, que pode crescer enquanto carrega.
            foreach (var delay in new[] { 150, 250, 400, 800, 1500 })
            {
                await Task.Delay(delay);
                if (isClosing) return;
                var size = await core.ExecuteScriptAsync(
                    "[document.documentElement.scrollWidth,Math.max(document.body?.offsetHeight??0,document.body?.scrollHeight??0)]");
                if (isClosing || JsonSerializer.Deserialize<double[]>(size) is not [var width, var height] || height < 1) continue;
                Width = Math.Clamp(width, 240, 800);
                Height = Math.Clamp(height, 60, 600);
            }
        }
        catch (Exception e) when (isClosing || e is COMException or InvalidOperationException or JsonException or ObjectDisposedException)
        {
            // Fechou enquanto abria.
        }
    }
}
