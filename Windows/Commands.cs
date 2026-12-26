using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;

namespace Brisa;

/// Um atalho. Letras e teclas com nome valem pela tecla; símbolos, pelo que está impresso nela.
record Shortcut(bool Ctrl, bool Shift, bool Alt, Key Key, char Symbol)
{
    static readonly Dictionary<string, Key> Names = new()
    {
        ["←"] = Key.Left, ["→"] = Key.Right, ["↑"] = Key.Up, ["↓"] = Key.Down,
        ["PgDn"] = Key.PageDown, ["PgUp"] = Key.PageUp,
    };

    public static Shortcut Parse(string text)
    {
        var parts = text.Split('+');
        var name = parts[^1];
        var key = Names.TryGetValue(name, out var named) ? named
            : name is [>= '0' and <= '9'] ? Key.D0 + (name[0] - '0')
            : Enum.TryParse<Key>(name, out var other) && !char.IsPunctuation(name[0]) ? other
            : Key.None;
        return new(parts.Contains("Ctrl"), parts.Contains("Shift"), parts.Contains("Alt"), key, key == Key.None ? name[0] : '\0');
    }

    public bool Matches(Key key, bool ctrl, bool shift, bool alt) =>
        ctrl == Ctrl && shift == Shift && alt == Alt && (Key != Key.None ? key == Key : Native.CharOf(key) == Symbol);
}

/// Um comando do Brisa: aparece no menu "⋯" e na lista de atalhos dos Ajustes.
class Command(string group, string title, string keys, Action run)
{
    public string Group => group;
    public string Title => title;
    /// "Ctrl+T | Ctrl+N": o primeiro é o que o menu mostra.
    public string Keys => keys;
    public Action Run => run;
    public Func<bool>? CanRun { get; init; }
    public Func<bool>? IsOn { get; init; }
    /// Só na lista dos Ajustes: no menu, seriam nove itens iguais.
    public bool IsOnlyListed { get; init; }
    public List<Shortcut> Shortcuts { get; } = [.. keys.Split(" | ", StringSplitOptions.RemoveEmptyEntries).Select(Shortcut.Parse)];
}

/// Todos os comandos e atalhos, na mesma ordem dos menus do Mac. Os de página valem para a janela rápida em uso.
class Commands
{
    readonly BrowserStore store;
    readonly MainWindow window;

    public List<Command> All { get; }
    /// Gestos que não são teclas, só para a lista dos Ajustes.
    public static readonly (string Group, string Title, string Keys)[] Gestures =
    [
        ("Abas", "Fechar aba com o mouse", "Botão do meio"),
        ("Abas", "Abrir link em segundo plano", "Ctrl+clique"),
        ("Abas", "Abrir link em nova aba", "Ctrl+Shift+clique"),
        ("Abas", "Aba 1 a 8 / última", "Ctrl+1 a Ctrl+8 / Ctrl+9"),
        ("Abas", "Ver a prévia da página", "Segurar o clique na aba"),
        ("Abas", "Mudar de lugar, fixar ou desafixar", "Arrastar a aba"),
        ("Abas", "Dividir a tela com outra aba", "Shift ao soltar a aba sobre ela"),
        ("Abas", "Mudar a largura da barra lateral", "Arrastar a borda dela"),
        ("Perfis", "Perfil 1 a 9", "Alt+1 a Alt+9"),
        ("Janela rápida", "Abrir link em janela rápida", "Ctrl+Alt+clique"),
        ("Página", "Colar sem formatação", "Ctrl+Shift+V"),
        ("Desenvolvedor", "Console JavaScript", "Ctrl+Shift+J"),
        ("Desenvolvedor", "Inspecionar elemento", "Botão direito > Inspecionar"),
    ];

    LittleWindow? Little => Application.Current.Windows.OfType<LittleWindow>().FirstOrDefault(w => w.IsActive);
    Tab? Tab => Little?.Little.Tab ?? store.SelectedTab;
    CoreWebView2? Page => Tab?.View?.CoreWebView2;

    public Commands(BrowserStore store, MainWindow window)
    {
        this.store = store;
        this.window = window;
        bool HasTab() => Tab != null;
        bool HasPage() => Page != null;
        // Mexem na janela principal; na rápida, mudariam algo que a pessoa não está vendo.
        bool IsMain() => Little is null;
        bool IsMainWithTab() => Little is null && store.SelectedTab != null;

        All =
        [
            // Ctrl+N: não abre outra janela; a de agora volta pronta para digitar.
            new("Abas", "Nova aba", "Ctrl+T | Ctrl+N", () => window.OpenCommand(CommandMode.NewTab)),
            new("Abas", "Fechar aba", "Ctrl+W | Ctrl+F4", () => { if (Tab is { } tab) store.Close(tab); }) { CanRun = HasTab },
            new("Abas", "Reabrir aba fechada", "Ctrl+Shift+T", () => { window.BringToFront(); store.ReopenClosed(); }),
            new("Abas", "Fechar abas não fixadas", "Ctrl+Shift+K", store.CloseUnpinned) { CanRun = IsMain },
            new("Abas", "Fixar ou desafixar aba", "Ctrl+D", () => store.TogglePin(store.SelectedTab!)) { CanRun = IsMainWithTab },
            new("Abas", "Dividir tela", "Ctrl+Shift+=", store.ToggleSplit)
            {
                CanRun = () => IsMainWithTab() && (store.SplitPartner != null || store.VisibleTabs.Count > 1),
                IsOn = () => store.SplitPartner != null,
            },
            new("Abas", "Próxima aba", "Ctrl+Alt+↓ | Ctrl+PgDn | Ctrl+Shift+]", () => store.Cycle(1)) { CanRun = IsMain },
            new("Abas", "Aba anterior", "Ctrl+Alt+↑ | Ctrl+PgUp | Ctrl+Shift+[", () => store.Cycle(-1)) { CanRun = IsMain },
            new("Abas", "Abas recentes (segure Ctrl)", "Ctrl+Tab", () => store.StepSwitcher(1)) { CanRun = IsMain },
            new("Abas", "Abas recentes, ao contrário", "Ctrl+Shift+Tab", () => store.StepSwitcher(-1)) { CanRun = IsMain },
            new("Abas", "Suspender abas em segundo plano", "", store.SuspendAllBackgroundTabs),

            new("Perfis", "Novo perfil…", "", AddSpace),
            new("Perfis", "Navegação anônima", "Ctrl+Shift+N", OpenPrivate),
            new("Perfis", "Próximo perfil", "Ctrl+Alt+→", () => store.CycleSpace(1)) { CanRun = IsMain },
            new("Perfis", "Perfil anterior", "Ctrl+Alt+←", () => store.CycleSpace(-1)) { CanRun = IsMain },

            new("Janela rápida", "Nova janela rápida", "Ctrl+Alt+N", () => store.OpenLittle()),
            new("Janela rápida", "Levar página para o perfil", "Ctrl+O", () => store.MoveLittle(Little!.Little, Little.Little.Space))
            {
                CanRun = () => Little?.Little.Tab.Url != null,
            },

            new("Navegação", "Ir para endereço", "Ctrl+L | Alt+D | F6", EditAddress),
            new("Navegação", "Voltar", "Alt+← | Ctrl+[", () => Page?.GoBack()) { CanRun = () => Tab?.CanGoBack == true },
            new("Navegação", "Avançar", "Alt+→ | Ctrl+]", () => Page?.GoForward()) { CanRun = () => Tab?.CanGoForward == true },
            new("Navegação", "Recarregar", "F5 | Ctrl+R", () => store.Reload(Tab!)) { CanRun = HasTab },
            new("Navegação", "Recarregar sem cache", "Ctrl+Shift+R | Ctrl+F5", () => store.Reload(Tab!, ignoreCache: true)) { CanRun = HasTab },
            new("Navegação", "Parar", "Ctrl+.", () => Page?.Stop()) { CanRun = () => Tab?.IsLoading == true },
            new("Navegação", "Histórico", "Ctrl+H", () => window.OpenCommand(CommandMode.History)),
            new("Navegação", "Pasta Downloads", "Ctrl+J", DownloadManager.OpenFolder),

            new("Página", "Buscar na página", "Ctrl+F", StartFinding) { CanRun = HasTab },
            new("Página", "Buscar próximo", "F3 | Ctrl+G", () => Find(backwards: false)) { CanRun = HasTab },
            new("Página", "Buscar anterior", "Shift+F3 | Ctrl+Shift+G", () => Find(backwards: true)) { CanRun = HasTab },
            new("Página", "Ir para a seleção", "Ctrl+Alt+J", GoToSelection) { CanRun = HasPage },
            new("Página", "Copiar endereço", "Ctrl+Shift+C", () => Copy(Tab!.Url, store.IsPrivate(Tab))) { CanRun = HasTab },
            new("Página", "Copiar endereço como Markdown", "Ctrl+Alt+Shift+C", () => Copy(Tab!.MarkdownLink, store.IsPrivate(Tab))) { CanRun = HasTab },
            new("Página", "Copiar endereço como citação", "Ctrl+Alt+Shift+Q", CopyQuote) { CanRun = HasPage },
            new("Página", "Copiar imagem da página", "Ctrl+Shift+2", CopySnapshot) { CanRun = HasPage },
            new("Página", "Salvar página como…", "Ctrl+Shift+S", () => _ = Page?.ShowSaveAsUIAsync()) { CanRun = HasPage },
            new("Página", "Imprimir…", "Ctrl+P", () => Page?.ShowPrintUI(CoreWebView2PrintDialogKind.Browser)) { CanRun = HasPage },
            new("Página", "Ampliar", "Ctrl+= | Ctrl+Shift+Add | Ctrl+Add", () => Zoom(z => z + 0.1)) { CanRun = HasPage },
            new("Página", "Reduzir", "Ctrl+- | Ctrl+Subtract", () => Zoom(z => z - 0.1)) { CanRun = HasPage },
            new("Página", "Tamanho original", "Ctrl+0 | Ctrl+NumPad0", () => Zoom(_ => 1)) { CanRun = HasPage },

            new("Janela", "Modo foco (esconde as abas)", "Ctrl+S", () => store.Prefs.TabsVisible = !store.Prefs.TabsVisible)
            {
                CanRun = IsMain, IsOn = () => !store.Prefs.TabsVisible,
            },
            new("Janela", "Barra de navegação", "Ctrl+Shift+D", () => store.Prefs.ShowsToolbar = !store.Prefs.ShowsToolbar)
            {
                CanRun = IsMain, IsOn = () => store.Prefs.ShowsToolbar,
            },
            new("Janela", "Tela cheia", "F11", ToggleFullScreen),
            new("Janela", "Fechar janela", "Ctrl+Shift+W", () => ((Window?)Little ?? window).Close()),
            new("Janela", "Ajustes…", "Ctrl+,", () => window.OpenSettings()),
            new("Janela", "Menu do Brisa", "Alt+F", window.OpenMenu) { IsOnlyListed = true },

            new("Desenvolvedor", "Inspetor da página", "F12 | Ctrl+Shift+I", () => Page?.OpenDevToolsWindow()) { CanRun = HasPage },
            new("Desenvolvedor", "Código-fonte", "Ctrl+U", () => store.NewTab("view-source:" + Tab!.Url, after: Tab)) { CanRun = HasPage },
        ];
    }

    // MARK: Teclado

    public void OnKey(object sender, KeyEventArgs e)
    {
        var key = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.DeadCharProcessed => e.DeadCharProcessedKey,
            _ => e.Key,
        };
        var ctrl = Native.WasDown(Key.LeftCtrl) || Native.WasDown(Key.RightCtrl);
        var shift = Native.WasDown(Key.LeftShift) || Native.WasDown(Key.RightShift);
        // Com Ctrl, só o Alt da esquerda: Ctrl+Alt com o da direita é o AltGr.
        var isRightAlt = Native.WasDown(Key.RightAlt);
        var alt = Native.WasDown(Key.LeftAlt) || (isRightAlt && !ctrl);
        // Só Ctrl (com ou sem Shift): Ctrl+Alt é o AltGr de teclados como o ABNT2.
        // O Alt da esquerda não se confunde com ele, então continua valendo.
        if (ctrl && isRightAlt) return;

        if (key is >= Key.D1 and <= Key.D9 && !shift && ctrl != alt)
        {
            if (Little is null)
            {
                if (ctrl) store.SelectTab(key - Key.D0);
                else store.SelectSpace(key - Key.D0);
            }
            e.Handled = true;
            return;
        }
        if (All.Find(c => c.Shortcuts.Any(s => s.Matches(key, ctrl, shift, alt))) is not { } command) return;
        e.Handled = true;
        if (command.CanRun?.Invoke() == false) return;
        // Fora do evento da tecla: abrir uma janela de dentro dele travaria o motor.
        window.Dispatcher.BeginInvoke(DispatcherPriorityForKeys, command.Run);
    }

    const System.Windows.Threading.DispatcherPriority DispatcherPriorityForKeys = System.Windows.Threading.DispatcherPriority.Input;

    // MARK: Menu

    /// O menu "⋯" (Alt+F): tudo o que o Brisa faz, com o atalho de cada coisa.
    public ContextMenu Menu(Updater updater)
    {
        var menu = new ContextMenu();
        foreach (var group in All.Where(c => !c.IsOnlyListed).GroupBy(c => c.Group))
        {
            var parent = new MenuItem { Header = group.Key };
            foreach (var command in group)
            {
                var item = Ui.Item(command.Title, command.Run, command.Keys.Split(" | ")[0], command.CanRun?.Invoke() != false);
                item.IsChecked = command.IsOn?.Invoke() == true;
                parent.Items.Add(item);
            }
            menu.Items.Add(parent);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Ui.Item("Importar links…", ImportLinks));
        menu.Items.Add(Ui.Item("Exportar abas e perfis…", ExportTabs));
        menu.Items.Add(Ui.Item("Limpar dados de navegação…", ClearData));
        menu.Items.Add(new Separator());
        if (updater.IsAvailable) menu.Items.Add(Ui.Item("Procurar atualizações…", updater.Check));
        menu.Items.Add(Ui.Item("Ajustes…", () => window.OpenSettings(), "Ctrl+,"));
        menu.Items.Add(Ui.Item("Sobre o Brisa", () => Dialogs.Show("Brisa", $"Versão {Updater.Version}")));
        menu.Items.Add(Ui.Item("Sair do Brisa", window.QuitIfSure));
        return menu;
    }

    // MARK: Ações

    public void AddSpace()
    {
        window.BringToFront();
        if (Dialogs.Text("Nome do novo perfil", "Criar") is not { } name) return;
        store.AddSpace(name);
        window.OpenCommand(CommandMode.NewTab);
    }

    public void OpenPrivate()
    {
        window.BringToFront();
        store.OpenPrivateSpace();
        window.OpenCommand(CommandMode.NewTab);
    }

    void EditAddress()
    {
        if (Little is { } little) little.EditAddress();
        else window.EditAddress();
    }

    void ToggleFullScreen()
    {
        if (Little is { } little) little.ToggleFullScreen();
        else window.ToggleFullScreen();
    }

    void StartFinding()
    {
        if (Tab is not { } tab) return;
        if (store.FindingTab != tab) store.StartFinding(tab);
        else if (Little is { } little) little.FocusFind();
        else window.FocusFind();
    }

    void Find(bool backwards)
    {
        if (store.FindText.Length == 0) StartFinding();
        else store.Find(Tab!, backwards);
    }

    async void GoToSelection() => await Script("getSelection().rangeCount&&getSelection().focusNode"
        + "&&(getSelection().focusNode.nodeType===1?getSelection().focusNode:getSelection().focusNode.parentElement).scrollIntoView({block:'center'})");

    void Zoom(Func<double, double> change)
    {
        if (Tab?.View is { } view) view.ZoomFactor = Math.Round(Math.Clamp(change(view.ZoomFactor), 0.5, 3), 2);
    }

    /// Texto selecionado na página, seguido do link dela.
    async void CopyQuote()
    {
        if (Tab is not { } tab) return;
        var result = await Script("getSelection().toString()");
        var lines = (JsonSerializer.Deserialize<string>(result ?? "\"\"") ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => $"> {l.TrimEnd()}\n").ToList();
        Copy(string.Concat(lines) + (lines.Count == 0 ? "" : "\n") + tab.MarkdownLink, store.IsPrivate(tab));
    }

    async Task<string?> Script(string code)
    {
        try
        {
            return Page is { } page ? await page.ExecuteScriptAsync(code) : null;
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ObjectDisposedException)
        {
            return null; // A página fechou no meio.
        }
    }

    async void CopySnapshot()
    {
        if (Page is not { } page) return;
        try
        {
            using var stream = new MemoryStream();
            await page.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
            stream.Position = 0;
            Clipboard.SetImage(System.Windows.Media.Imaging.BitmapFrame.Create(stream,
                System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad));
        }
        catch (Exception e) when (e is COMException or InvalidOperationException)
        {
            Dialogs.Show("Não foi possível copiar a imagem", e.Message);
        }
    }

    /// O que vem de uma aba anônima não entra no histórico da área de transferência (Win+V) nem vai para outros PCs.
    public static void Copy(string? text, bool isPrivate = false)
    {
        if (string.IsNullOrEmpty(text)) return;
        try
        {
            var data = new DataObject(DataFormats.UnicodeText, text);
            if (isPrivate)
                foreach (var name in new[] { "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
                    data.SetData(name, new MemoryStream(BitConverter.GetBytes(0)));
            Clipboard.SetDataObject(data, copy: true);
        }
        catch (COMException e)
        {
            // Outro programa está segurando a área de transferência.
            Dialogs.Show("Não foi possível copiar", e.Message);
        }
    }

    // MARK: Importar, exportar e limpar

    public async void ClearData()
    {
        const string message = "Apaga o histórico, os cookies, o cache e o preenchimento de formulários deste perfil e dos que usam os mesmos logins. "
                               + "Você sairá das contas conectadas. As abas continuam abertas.";
        if (Dialogs.Confirm($"Limpar dados do perfil “{store.CurrentSpace.Name}”?", message, "Limpar")) await store.ClearBrowsingData();
    }

    public void ImportLinks()
    {
        window.BringToFront();
        var panel = new Microsoft.Win32.OpenFileDialog { Title = "Escolha um arquivo com links (texto, HTML, favoritos exportados…)" };
        if (panel.ShowDialog(window) != true) return;
        try
        {
            var links = LinkImporter.LoadLinks(panel.FileName);
            if (links.Count == 0) Dialogs.Show("Nenhum link encontrado", "O arquivo não contém endereços http ou https.");
            else if (Dialogs.Confirm($"Importar {links.Count} links?", "Eles entram no perfil “Importado”.", "Importar"))
                store.ImportLinks(links, "Importado");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Dialogs.Show("Não foi possível ler o arquivo", e.Message);
        }
    }

    public void ExportTabs()
    {
        var panel = new Microsoft.Win32.SaveFileDialog { FileName = "Abas do Brisa.md", Filter = "Markdown (*.md)|*.md|Todos os arquivos (*.*)|*.*" };
        if (panel.ShowDialog() != true) return;
        try
        {
            File.WriteAllText(panel.FileName, store.ExportMarkdown());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Dialogs.Show("Não foi possível exportar", e.Message);
        }
    }
}
