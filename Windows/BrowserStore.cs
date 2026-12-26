using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Brisa;

/// Uma página fora das listas de abas. Fechar a descarta; Ctrl+O a leva para o perfil, sem recarregar.
class Little(Tab tab, Space space)
{
    public Tab Tab => tab;
    /// Perfil de onde vêm os logins e para onde vai o histórico.
    public Space Space => space;
    /// A página fechada pode voltar com Ctrl+Shift+T?
    public bool IsRemembered { get; set; } = true;
}

/// Abas recentes do Ctrl+Tab, da mais nova para a mais antiga, e a destacada.
record Switcher(List<Tab> Tabs, int Index);

/// O que a barra de endereço sugere: uma aba aberta ou uma página do histórico.
record Suggestion(Tab? Tab, HistoryEntry? Entry);

/// Onde a aba arrastada cai em relação à outra.
enum DropPlace { Before, After, Split }

/// O que todas as janelas dividem: a sessão salva, o histórico e o motor.
class SharedState
{
    public Session Session { get; } = Session.Load();
    /// Uma por janela. A primeira é a principal: a escolha dela é a que fica salva.
    public List<BrowserStore> Windows { get; } = [];
    /// Um ambiente só: todas as abas dividem o mesmo processo principal do motor.
    /// Volta a ser null se o motor cair ou faltar, para a próxima aba criar outro.
    public Task<CoreWebView2Environment>? Environment { get; set; }
    /// Perfis do motor já limpos do que ele guarda sem criptografia, desde que o Brisa abriu.
    public Dictionary<string, Task> Cleaned { get; } = [];
    public List<(string Url, string Title, Space Space)> ClosedTabs { get; } = [];
    public Dictionary<string, History> Histories { get; } = [];
    public List<Little> Littles { get; } = [];
    public DispatcherTimer SaveTimer { get; } = new() { Interval = TimeSpan.FromSeconds(1) };
    /// Uma página chamou window.close(): só a aba dela fecha, não o Brisa.
    public bool IsPageClosing { get; set; }
    public Preferences Prefs { get; }
    public DownloadManager Downloads { get; } = new();
    public ContentBlocker Blocker { get; }
    public ExtensionManager Extensions { get; }

    public SharedState(Preferences prefs, BrowserStore first)
    {
        Prefs = prefs;
        Blocker = new(prefs);
        Extensions = new(first);
        if (Session.Spaces.Count == 0) Session.Spaces.Add(new Space());
        SaveTimer.Tick += (_, _) => Save();
    }

    public void Save()
    {
        SaveTimer.Stop();
        if (Windows.FirstOrDefault() is { } main)
        {
            Session.Current = Session.Spaces.IndexOf(main.CurrentSpace);
            foreach (var space in Session.Spaces) space.SelectedTab = main.SelectedIn(space);
        }
        Session.Save();
    }
}

/// Estado de uma janela: o perfil, as abas e a seleção dela. Os perfis e a sessão salva são os mesmos
/// em todas. Não conhece a janela: avisa pelos eventos.
class BrowserStore
{
    readonly SharedState shared;
    readonly WebDelegate webDelegate = new();
    readonly DispatcherTimer idleTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    /// Aba escolhida em cada perfil, nesta janela.
    readonly Dictionary<Space, Tab> selected = [];
    Space current;

    Session session => shared.Session;
    List<(string Url, string Title, Space Space)> closedTabs => shared.ClosedTabs;
    Dictionary<string, History> histories => shared.Histories;
    List<Little> littles => shared.Littles;

    /// Mudou algo que a janela mostra: perfil, lista de abas, seleção, busca…
    public event Action? Changed;
    /// A página precisa de um lugar para o motor terminar de abri-la.
    public event Action<Tab, WebView2>? ViewCreated;
    /// O motor da página já existe, ou ela veio de outra janela: agora pode ir para a tela desta.
    public event Action<Tab, WebView2>? ViewReady;
    public event Action<Tab, WebView2>? ViewReleased;
    public event Action<Little>? LittleOpened;
    public event Action<Little>? LittleClosed;
    /// Um vídeo ou jogo da página pediu (ou deixou) a tela inteira.
    public event Action<Tab, bool>? FullScreenChanged;
    /// Uma aba aberta pela janela rápida, ou vinda de outra janela, precisa ser vista.
    public event Action? MainWindowNeeded;
    /// O mesmo para a página de uma janela rápida.
    public event Action<Little>? LittleNeeded;
    /// A aba foi solta fora do Brisa: ela quer uma janela só para ela.
    public event Action<Tab>? ApartRequested;
    /// A última aba desta janela saiu, e há outra janela aberta.
    public event Action? Emptied;
    /// Mostra um aviso; definido pela janela.
    public Action<string> ShowMessage { get; set; } = _ => { };
    /// Soltar a aba arrastada onde o mouse está agora abre outra janela? Definido pela janela.
    public Func<bool> IsDragAway { get; set; } = () => false;
    /// Uma página chamou window.close(): só a aba dela fecha, não o Brisa.
    public bool IsPageClosing { get => shared.IsPageClosing; set => shared.IsPageClosing = value; }

    public Preferences Prefs => shared.Prefs;
    public DownloadManager Downloads => shared.Downloads;
    public ContentBlocker Blocker => shared.Blocker;
    public ExtensionManager Extensions => shared.Extensions;

    public IReadOnlyList<Space> Spaces => session.Spaces;
    public IReadOnlyList<Little> Littles => littles;
    public Space CurrentSpace => current;
    public Tab? SelectedTab => SelectedIn(current);
    /// A primeira janela, que guarda o tamanho e a escolha para a próxima vez.
    public bool IsMain => shared.Windows.FirstOrDefault() == this;
    /// Abas na ordem em que aparecem na barra lateral.
    public List<Tab> VisibleTabs => current.OrderedTabs(this);
    /// A aba ao lado da selecionada, quando a tela está dividida.
    public Tab? SplitPartner => SelectedTab is { } tab ? PartnerOf(tab) : null;
    /// As de todas as janelas, contando as rápidas.
    IEnumerable<Tab> AllTabs => session.Spaces.SelectMany(s => s.Tabs).Concat(littles.Select(l => l.Tab));
    IEnumerable<Tab> OwnTabs => AllTabs.Where(t => t.Owner == this);

    /// Aba com a barra de busca aberta.
    public Tab? FindingTab { get; private set; }
    public bool IsFinding => FindingTab != null;
    public string FindText { get; set; } = "";
    public string FindStatus { get; private set; } = "";
    public Switcher? Switcher { get; private set; }

    /// A primeira janela: fica com todas as abas da sessão salva.
    public BrowserStore(Preferences prefs)
    {
        shared = new(prefs, this);
        current = session.Spaces[Math.Clamp(session.Current, 0, session.Spaces.Count - 1)];
        foreach (var space in session.Spaces)
        {
            foreach (var tab in space.Tabs) tab.Owner = this;
            SelectIn(space, space.SelectedTab);
        }
        Join();
    }

    /// Mais uma janela, ainda sem abas.
    public BrowserStore(BrowserStore other)
    {
        shared = other.shared;
        current = other.current;
        Join();
    }

    void Join()
    {
        shared.Windows.Add(this);
        idleTimer.Tick += (_, _) =>
        {
            if (Native.IsMemoryLow) SuspendAllBackgroundTabs();
            else SuspendIdleTabs();
        };
    }

    /// Chamado quando a janela já ouve os eventos.
    public async void Start()
    {
        idleTimer.Start();
        Notify();
        await Blocker.Prepare();
        // Só as abas visíveis são carregadas, já com o bloqueador; as outras esperam o clique.
        ShowSelected();
        ExpireHistory();
        await Blocker.UpdateIfNeeded();
    }

    public void Save() => shared.Save();

    public void ScheduleSave()
    {
        shared.SaveTimer.Stop();
        shared.SaveTimer.Start();
    }

    /// Fecha tudo o que ainda não foi para o disco.
    public void SaveAll()
    {
        Save();
        foreach (var history in histories.Values) history.SaveNow();
    }

    /// Os perfis são os mesmos em todas as janelas: o que muda em uma pode aparecer nas outras.
    void Notify()
    {
        foreach (var space in session.Spaces)
            foreach (var tab in space.Tabs)
            {
                tab.IsSelected = tab == tab.Owner?.SelectedIn(space);
                tab.IsSplit = space.PairOf(tab) != null;
            }
        foreach (var window in shared.Windows.ToList()) window.Changed?.Invoke();
    }

    // MARK: Consultas

    /// Aba escolhida no perfil, nesta janela.
    public Tab? SelectedIn(Space space) => selected.GetValueOrDefault(space);

    void SelectIn(Space space, Tab? tab)
    {
        if (tab is null) selected.Remove(space);
        else selected[space] = tab;
    }

    /// Perfil da aba, esteja ela em uma lista ou na janela rápida.
    public Space? SpaceOf(Tab tab) => session.Spaces.Find(s => s.Tabs.Contains(tab)) ?? LittleOf(tab)?.Space;

    public Little? LittleOf(Tab tab) => littles.Find(l => l.Tab == tab);

    public Tab? PartnerOf(Tab tab) => session.Spaces.Find(s => s.Tabs.Contains(tab))?.PairOf(tab)?.PartnerOf(tab);

    /// Aba na tela agora: a selecionada, a que está ao lado dela ou a de uma janela rápida.
    public bool IsShowing(Tab tab) => tab == SelectedTab || tab == SplitPartner || LittleOf(tab) != null;

    public bool IsPrivate(Tab tab) => SpaceOf(tab)?.IsPrivate == true;

    // MARK: Perfis

    public void SelectSpace(Space space)
    {
        if (SelectedTab is { } old) old.LastActive = DateTime.UtcNow;
        StopFinding();
        current = space;
        ShowSelected();
        ScheduleSave();
    }

    public void SelectSpace(int number)
    {
        if (session.Spaces.ElementAtOrDefault(number - 1) is { } space) SelectSpace(space);
    }

    public void CycleSpace(int step)
    {
        var count = session.Spaces.Count;
        if (count > 1) SelectSpace(session.Spaces[(session.Spaces.IndexOf(current) + step + count) % count]);
    }

    public void AddSpace(string name) => AddSpace(new Space
    {
        Name = name,
        Color = FreeColor(),
        Symbol = Space.Symbols[session.Spaces.Count % Space.Symbols.Length],
        HasOwnLogins = true,
    });

    void AddSpace(Space space)
    {
        session.Spaces.Add(space);
        SelectSpace(space);
    }

    string FreeColor() => Space.Colors.FirstOrDefault(c => session.Spaces.All(s => s.Color != c))
                          ?? Space.Colors[session.Spaces.Count % Space.Colors.Length];

    public void OpenPrivateSpace()
    {
        if (session.Spaces.Find(s => s.IsPrivate) is { } existing) SelectSpace(existing);
        else AddSpace(new Space { Name = "Anônimo", Color = "#5C6673", Symbol = Space.PrivateSymbol, HasOwnLogins = true, IsPrivate = true });
    }

    public void ClosePrivateSpace()
    {
        if (session.Spaces.Find(s => s.IsPrivate) is { } space) DeleteSpace(space);
    }

    /// Nome, cor ou ícone mudou nos Ajustes.
    public void SpaceEdited()
    {
        Notify();
        ScheduleSave();
    }

    /// Liga ou desliga os logins próprios. As páginas abertas são recarregadas com os novos cookies.
    public void SetOwnLogins(Space space, bool isOn)
    {
        if (space.IsPrivate || space.HasOwnLogins == isOn) return;
        var little = littles.Where(l => l.Space == space).Select(l => l.Tab).ToList();
        foreach (var tab in space.Tabs.Concat(little)) Release(tab);
        space.HasOwnLogins = isOn;
        foreach (var tab in little) _ = (tab.Owner ?? this).Wake(tab, space);
        foreach (var window in shared.Windows.ToList()) window.ShowSelected();
        ScheduleSave();
    }

    public void DeleteSpace(Space space)
    {
        if (session.Spaces.Count < 2) return;
        foreach (var little in littles.Where(l => l.Space == space).ToList()) Close(little.Tab, remember: false);

        var index = session.Spaces.IndexOf(space);
        var tabs = space.Tabs.ToList();
        var windows = shared.Windows.ToList();
        session.Spaces.Remove(space);
        foreach (var window in windows)
        {
            window.selected.Remove(space);
            // Apagando o perfil da tela, mostra o anterior.
            if (window.current == space) window.current = session.Spaces[Math.Max(0, index - 1)];
        }
        closedTabs.RemoveAll(c => c.Space == space);
        foreach (var tab in tabs) Release(tab);
        if (space.IsPrivate)
        {
            // O motor descarta cookies e cache ao fechar a última página anônima.
            Downloads.ForgetPrivate();
            Blocker.ForgetPrivate();
        }
        else _ = EraseOwnData(space);
        foreach (var window in windows) window.ShowSelected();
        Save();
        foreach (var window in windows.Where(w => tabs.Any(t => t.Owner == w))) window.CloseIfEmpty();
    }

    /// Apaga histórico, cookies e cache próprios do perfil. Mesmo com os logins próprios
    /// desligados agora, pode haver dados de quando estavam ligados.
    async Task EraseOwnData(Space space)
    {
        var file = HistoryFile(space.Id);
        if (histories.Remove(file, out var history)) history.Clear();
        else Storage.Delete(file);
        await WithProfile(new Space { Id = space.Id, HasOwnLogins = true }, profile =>
        {
            profile.Delete();
            return Task.CompletedTask;
        });
    }

    /// Limpa o perfil atual (e os que dividem os mesmos logins com ele).
    public async Task ClearBrowsingData()
    {
        var space = CurrentSpace;
        HistoryOf(space)?.Clear();
        closedTabs.Clear();
        await WithProfile(space, profile => profile.ClearBrowsingDataAsync(
            CoreWebView2BrowsingDataKinds.AllSite | CoreWebView2BrowsingDataKinds.DiskCache
            | CoreWebView2BrowsingDataKinds.BrowsingHistory | CoreWebView2BrowsingDataKinds.DownloadHistory
            // Nomes, endereços e o que mais o motor guarda dos formulários.
            | CoreWebView2BrowsingDataKinds.GeneralAutofill | CoreWebView2BrowsingDataKinds.PasswordAutosave));
        Reload();
    }

    /// Só dá para mexer nos dados de um perfil por uma página dele. Sem nenhuma carregada, abre uma escondida.
    async Task WithProfile(Space space, Func<CoreWebView2Profile, Task> action)
    {
        if (LiveProfileOf(space) is { } loaded)
        {
            await action(loaded);
            return;
        }
        var tab = new Tab();
        var view = new WebView2();
        ViewCreated?.Invoke(tab, view);
        try
        {
            await CreateEngine(view, space);
            await action(view.CoreWebView2.Profile);
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or WebView2RuntimeNotFoundException)
        {
            ShowMessage($"Não foi possível apagar os dados do perfil: {e.Message}");
        }
        ViewReleased?.Invoke(tab, view);
        view.Dispose();
    }

    /// O perfil do motor, se alguma página dele estiver carregada.
    CoreWebView2Profile? LiveProfileOf(Space space)
    {
        var name = ProfileName(space);
        return AllTabs.Where(t => SpaceOf(t) is { } s && ProfileName(s) == name && s.IsPrivate == space.IsPrivate)
            .Select(t => t.View?.CoreWebView2).FirstOrDefault(c => c != null)?.Profile;
    }

    /// Perfis com logins próprios têm cookies e dados separados; os outros dividem o padrão.
    static string? ProfileName(Space space) =>
        space.IsPrivate ? "anonimo" : space.HasOwnLogins ? space.Id.ToString("N") : null;

    // MARK: Notificações

    /// Sites do perfil que já pediram para notificar, e a resposta. Null se nenhuma página dele está carregada.
    public async Task<List<(string Origin, bool IsAllowed)>?> NotifyingSites(Space space)
    {
        if (LiveProfileOf(space) is not { } profile) return null;
        try
        {
            return [.. (await profile.GetNonDefaultPermissionSettingsAsync())
                .Where(s => s.PermissionKind == CoreWebView2PermissionKind.Notifications)
                .Select(s => (s.PermissionOrigin, s.PermissionState == CoreWebView2PermissionState.Allow))
                .OrderBy(s => s.PermissionOrigin)];
        }
        catch (Exception e) when (e is COMException or InvalidOperationException)
        {
            return null; // O perfil fechou no meio.
        }
    }

    public async void SetNotifies(Space space, string origin, bool isAllowed)
    {
        if (LiveProfileOf(space) is not { } profile) return;
        try
        {
            await profile.SetPermissionStateAsync(CoreWebView2PermissionKind.Notifications, origin,
                isAllowed ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny);
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException)
        {
            ShowMessage($"Não foi possível mudar as notificações do site: {e.Message}");
        }
    }

    /// Suspensa, a página não teria como avisar de nada.
    static async Task<bool> MayNotify(Tab tab)
    {
        if (tab.View?.CoreWebView2 is not { } core || tab.IsSuspended) return false;
        try
        {
            return await core.ExecuteScriptAsync("window.Notification?.permission") == "\"granted\"";
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ObjectDisposedException)
        {
            return false; // A página fechou no meio.
        }
    }

    // MARK: Histórico

    static string HistoryFile(Guid id) => $"historico-{id:N}.json";

    /// Perfis com logins próprios também têm histórico próprio. Anônimo não tem nenhum.
    History? HistoryOf(Space space)
    {
        if (space.IsPrivate) return null;
        var file = space.HasOwnLogins ? HistoryFile(space.Id) : "historico.json";
        if (!histories.TryGetValue(file, out var history)) histories[file] = history = new History(file, Prefs);
        return history;
    }

    public void Record(string url, Tab tab)
    {
        if (SpaceOf(tab) is { } space) HistoryOf(space)?.Record(url, tab.Title);
    }

    /// Com um prazo escolhido nos Ajustes, apaga as páginas vencidas de todos os perfis.
    public void ExpireHistory()
    {
        if (Prefs.HistoryDays == 0) return;
        foreach (var space in session.Spaces) HistoryOf(space)?.Expire();
    }

    public List<Suggestion> Suggest(string text, bool onlyHistory, Tab? owner)
    {
        var query = text.Trim().ToLowerInvariant();
        var space = (owner is null ? null : SpaceOf(owner)) ?? CurrentSpace;
        var history = HistoryOf(space);
        if (onlyHistory)
        {
            var found = query.Length == 0 ? history?.Recent(10) : history?.Search(query, 10);
            return [.. (found ?? []).Select(e => new Suggestion(null, e))];
        }
        if (query.Length == 0) return [];
        // Abas anônimas só aparecem nas sugestões do próprio perfil anônimo.
        var tabs = session.Spaces.Where(s => !s.IsPrivate || s == space).SelectMany(s => s.Tabs)
            .Where(t => t != (owner ?? SelectedTab)
                        && (t.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                            || t.Url?.Contains(query, StringComparison.OrdinalIgnoreCase) == true));
        return [.. tabs.Take(3).Select(t => new Suggestion(t, null)),
                .. (history?.Search(query, 5) ?? []).Select(e => new Suggestion(null, e))];
    }

    // MARK: Abas

    public Tab NewTab(string url, bool select = true, Tab? after = null, string? title = null)
    {
        var tab = new Tab { Url = url, Title = title ?? Tab.HostOf(url) ?? url, Owner = this };
        var space = (after is null ? null : SpaceOf(after)) ?? CurrentSpace;
        // Uma aba vinda da janela rápida não tem vizinha na lista: vai para o fim.
        space.Tabs.Insert(after != null && space.Tabs.Contains(after) ? space.Tabs.IndexOf(after) + 1 : space.Tabs.Count, tab);
        if (select)
        {
            Select(tab);
            if (after != null && LittleOf(after) != null) MainWindowNeeded?.Invoke();
        }
        else
        {
            _ = Wake(tab, space);
            Notify();
        }
        ScheduleSave();
        return tab;
    }

    public void Select(Tab tab)
    {
        if (session.Spaces.Find(s => s.Tabs.Contains(tab)) is not { } space) return;
        if (tab.Owner is { } owner && owner != this)
        {
            owner.Select(tab);
            owner.MainWindowNeeded?.Invoke();
            return;
        }
        if (SelectedTab is { } old) old.LastActive = DateTime.UtcNow;
        SelectIn(space, tab);
        SelectSpace(space);
    }

    /// Mostra a aba e a janela dela, que pode estar minimizada ou atrás de outro programa.
    public void Reveal(Tab tab)
    {
        if (LittleOf(tab) is { } little)
        {
            LittleNeeded?.Invoke(little);
            return;
        }
        if (SpaceOf(tab) is null) return;
        Select(tab);
        MainWindowNeeded?.Invoke();
    }

    /// Ctrl+9 vai para a última, como nos outros navegadores.
    public void SelectTab(int number)
    {
        var tabs = VisibleTabs;
        if ((number == 9 ? tabs.LastOrDefault() : tabs.ElementAtOrDefault(number - 1)) is { } tab) Select(tab);
    }

    public void Cycle(int step)
    {
        var tabs = VisibleTabs;
        if (tabs.Count == 0) return;
        var current = SelectedTab is { } tab ? tabs.IndexOf(tab) : 0;
        Select(tabs[((current + step) % tabs.Count + tabs.Count) % tabs.Count]);
    }

    /// Fechar uma aba que não está na tela não muda a que está.
    public void Close(Tab tab, bool remember = true)
    {
        if (LittleOf(tab) is { } little)
        {
            little.IsRemembered = remember;
            LittleClosed?.Invoke(little);
            return;
        }
        if (tab.Owner is { } owner && owner != this)
        {
            owner.Close(tab, remember);
            return;
        }
        if (SpaceOf(tab) is not { } space) return;
        var wasSelected = SelectedIn(space) == tab;
        var next = NextAfter(tab, space);
        space.Pairs.RemoveAll(p => p.Contains(tab));

        // Como no Arc: fechar uma aba fixada só a descarrega.
        if (tab.IsPinned) Unload(tab);
        else
        {
            if (remember) RememberClosed(tab, space);
            space.Tabs.Remove(tab);
            Release(tab);
        }

        if (wasSelected) SelectIn(space, next);
        // Fechar a última aba anônima encerra a sessão e apaga os cookies dela.
        if (space.IsPrivate && space.Tabs.Count == 0 && session.Spaces.Count > 1)
        {
            DeleteSpace(space);
            return;
        }
        if (wasSelected && space == CurrentSpace) ShowSelected();
        else Notify();
        Save();
        CloseIfEmpty();
    }

    /// Quem assume a tela quando a aba escolhida sai dela.
    Tab? NextAfter(Tab tab, Space space)
    {
        // Vizinha na ordem visual, para a seleção não pular para longe.
        var ordered = space.OrderedTabs(this);
        var following = ordered.Skip(ordered.IndexOf(tab) + 1).FirstOrDefault(t => !t.IsPinned);
        return PartnerOf(tab)
               ?? (tab.Opener is { } opener && ordered.Contains(opener) ? opener : null)
               ?? following
               ?? ordered.LastOrDefault(t => t != tab && !t.IsPinned);
    }

    void RememberClosed(Tab tab, Space space)
    {
        if (space.IsPrivate || tab.Url is not { } url) return;
        closedTabs.Add((url, tab.Title, space));
        if (closedTabs.Count > 100) closedTabs.RemoveAt(0);
    }

    /// Ctrl+Shift+K. As abas fechadas voltam, uma a uma, com Ctrl+Shift+T.
    public void CloseUnpinned()
    {
        // A selecionada por último: fechá-la antes carregaria as vizinhas à toa.
        foreach (var tab in VisibleTabs.Where(t => !t.IsPinned).OrderBy(t => t == SelectedTab)) Close(tab);
    }

    public void ReopenClosed()
    {
        if (closedTabs.Count == 0) return;
        var last = closedTabs[^1];
        closedTabs.RemoveAt(closedTabs.Count - 1);
        if (session.Spaces.Contains(last.Space)) current = last.Space;
        NewTab(last.Url, title: last.Title);
    }

    public void TogglePin(Tab tab)
    {
        if (LittleOf(tab) != null) return;
        tab.IsPinned = !tab.IsPinned;
        Notify();
        ScheduleSave();
    }

    /// Descarrega uma aba fixada e a devolve ao endereço em que foi fixada.
    void Unload(Tab tab)
    {
        Release(tab);
        if (tab.HomeUrl is not { } home || home == tab.Url) return;
        if (Tab.HostOf(home) != tab.Host)
        {
            tab.Title = Tab.HostOf(home) ?? tab.Title;
            tab.Icon = null;
        }
        tab.Url = home;
    }

    public void ReturnHome(Tab tab)
    {
        Unload(tab);
        if (IsShowing(tab)) ShowSelected();
        ScheduleSave();
    }

    public void UpdateHome(Tab tab)
    {
        tab.HomeUrl = tab.Url;
        ScheduleSave();
    }

    public void Move(Tab tab, Space target)
    {
        if (SpaceOf(tab) is not { } origin || origin == target || origin.IsPrivate != target.IsPrivate) return;
        var wasSelected = SelectedIn(origin) == tab;
        // Com logins diferentes, a página precisa renascer com os cookies do destino.
        if (ProfileName(origin) != ProfileName(target)) Release(tab);
        origin.Pairs.RemoveAll(p => p.Contains(tab));
        origin.Tabs.Remove(tab);
        target.Tabs.Add(tab);
        if (wasSelected) SelectIn(origin, origin.Tabs.LastOrDefault(t => t.Owner == this));
        ShowSelected();
        ScheduleSave();
    }

    // MARK: Várias janelas

    /// É a única aba da janela, contando todos os perfis.
    public bool IsAlone(Tab tab) => OwnTabs.All(t => t == tab);

    /// Perfis e abas saíram todos daqui, e há outra janela aberta.
    public bool IsEmpty => shared.Windows.Count > 1 && !OwnTabs.Any();

    public void OpenApart(Tab tab) => ApartRequested?.Invoke(tab);

    /// A janela acabou de abrir para esta aba, que vem de outra.
    public void StartWith(Tab tab)
    {
        idleTimer.Start();
        if (SpaceOf(tab) is { } space) current = space;
        Take(tab);
        Select(tab);
    }

    /// A aba arrastada pode cair no perfil da tela? Anônimas e comuns não se misturam.
    public bool CanTake(Tab tab) => tab.Owner == this || IsPrivate(tab) == current.IsPrivate;

    /// Traz a aba de outra janela, com a página como está.
    void Take(Tab tab)
    {
        if (tab.Owner is not { } origin || origin == this || LittleOf(tab) != null || SpaceOf(tab) is not { } space) return;
        var wasSelected = origin.SelectedIn(space) == tab;
        var next = origin.NextAfter(tab, space);
        space.Pairs.RemoveAll(p => p.Contains(tab));
        if (origin.FindingTab == tab) origin.StopFinding();
        origin.Switcher = null;

        // Com o motor ainda abrindo, a página não pode mudar de lugar: Wake a entrega a esta janela depois.
        var view = tab.View?.CoreWebView2 is null ? null : tab.View;
        if (view != null) origin.ViewReleased?.Invoke(tab, view);
        tab.Owner = this;
        if (wasSelected) origin.SelectIn(space, next);
        if (view != null) ViewReady?.Invoke(tab, view);

        if (origin.current == space) origin.ShowSelected();
        else Notify();
        ScheduleSave();
        origin.CloseIfEmpty();
    }

    /// Como em outros navegadores, uma janela sem abas só fica aberta se for a única.
    void CloseIfEmpty()
    {
        if (IsEmpty) Emptied?.Invoke();
    }

    /// A pessoa fechou esta janela, e há outra aberta. As abas fecham com ela e voltam com Ctrl+Shift+T.
    /// Vão para a outra as fixadas e, se esta for a principal, todas: nada da sessão salva se perde.
    public void Leave()
    {
        if (shared.Windows.Count < 2) return;
        var wasMain = IsMain;
        StopFinding();
        foreach (var little in littles.Where(l => l.Tab.Owner == this).ToList()) Close(little.Tab);
        idleTimer.Stop();
        shared.Windows.Remove(this);
        var heir = shared.Windows[0];
        foreach (var space in session.Spaces.ToList())
        {
            foreach (var tab in space.Tabs.Where(t => t.Owner == this).ToList())
            {
                if (wasMain || tab.IsPinned)
                {
                    if (wasMain) Release(tab);
                    else Unload(tab);
                    tab.Owner = heir;
                    continue;
                }
                space.Pairs.RemoveAll(p => p.Contains(tab));
                RememberClosed(tab, space);
                space.Tabs.Remove(tab);
                Release(tab);
            }
            if (wasMain && SelectedIn(space) is { } last) heir.selected.TryAdd(space, last);
            // Eram as últimas abas anônimas: a sessão termina.
            if (space.IsPrivate && space.Tabs.Count == 0) heir.DeleteSpace(space);
        }
        heir.ShowSelected();
        Save();
    }

    // MARK: Dividir tela

    /// Põe `other` à direita de `tab`, desfazendo pares anteriores das duas.
    public void Split(Tab tab, Tab other)
    {
        if (tab == other || tab.Owner != other.Owner || SpaceOf(tab) is not { } space || !space.Tabs.Contains(other)) return;
        space.Pairs.RemoveAll(p => p.Contains(tab) || p.Contains(other));
        space.Pairs.Add(new(tab, other));
        Select(other);
    }

    public void Unsplit(Tab tab)
    {
        SpaceOf(tab)?.Pairs.RemoveAll(p => p.Contains(tab));
        ShowSelected();
        ScheduleSave();
    }

    /// Desfaz a divisão ou põe ao lado a aba usada por último.
    public void ToggleSplit()
    {
        if (SelectedTab is not { } tab) return;
        if (SplitPartner != null) Unsplit(tab);
        else if (VisibleTabs.Where(t => t != tab).MaxBy(t => t.LastActive) is { } recent) Split(tab, recent);
    }

    /// Aba arrastada sobre outra: no meio, divide a tela com ela; na borda, muda de lugar
    /// e, se sair de perto do seu par, desfaz a divisão.
    public void DropTab(Tab dragged, Tab target, DropPlace place)
    {
        if (dragged == target || !CanTake(dragged)) return;
        var isNew = TakeHere(dragged);
        if (place == DropPlace.Split)
        {
            if (PartnerOf(target) != dragged) Split(target, dragged);
            return;
        }
        if (PartnerOf(dragged) != target) Unsplit(dragged);
        // Coloca a aba antes (ou depois) da outra, adotando a seção dela.
        if (SpaceOf(target) is not { } space || !space.Tabs.Remove(dragged)) return;
        dragged.IsPinned = target.IsPinned;
        space.Tabs.Insert(space.Tabs.IndexOf(target) + (place == DropPlace.After ? 1 : 0), dragged);
        FinishDrop(dragged, isNew);
    }

    /// Aba arrastada para um espaço vazio da lista: sai do par. Se veio da outra seção, é fixada
    /// ou desafixada e vai para o fim desta.
    public void DropInSection(Tab tab, bool isPinned)
    {
        if (!CanTake(tab)) return;
        var isNew = TakeHere(tab);
        if (PartnerOf(tab) != null) Unsplit(tab);
        if (!isNew && tab.IsPinned == isPinned) return;
        if (SpaceOf(tab) is not { } space || !space.Tabs.Remove(tab)) return;
        tab.IsPinned = isPinned;
        space.Tabs.Add(tab);
        FinishDrop(tab, isNew);
    }

    /// Traz para o perfil da tela uma aba de outra janela. Falso se ela já era desta.
    bool TakeHere(Tab tab)
    {
        if (tab.Owner == this) return false;
        Take(tab);
        Move(tab, current);
        return true;
    }

    void FinishDrop(Tab tab, bool isNew)
    {
        if (isNew)
        {
            Select(tab);
            MainWindowNeeded?.Invoke();
        }
        else Notify();
        ScheduleSave();
    }

    /// A seleção está só acompanhando o foco. A página já o tem: pedi-lo de novo
    /// faria as duas da tela dividida o disputarem sem fim.
    public bool IsFollowingFocus { get; private set; }

    /// Clique em uma das páginas divididas: ela passa a receber o teclado.
    public void FocusPane(Tab tab)
    {
        if (tab != SplitPartner) return;
        IsFollowingFocus = true;
        try
        {
            Select(tab);
        }
        finally
        {
            IsFollowingFocus = false;
        }
    }

    // MARK: Abas recentes (Ctrl+Tab)

    /// Cada toque avança na lista; soltar o Ctrl abre a aba destacada.
    public void StepSwitcher(int step)
    {
        if (Switcher is null)
        {
            var others = VisibleTabs.Where(t => t != SelectedTab).OrderByDescending(t => t.LastActive);
            List<Tab> tabs = [.. (SelectedTab is { } tab ? others.Prepend(tab) : others).Take(5)];
            if (tabs.Count < 2) return;
            Switcher = new(tabs, 0);
            foreach (var shown in tabs) RefreshPreview(shown);
        }
        var count = Switcher.Tabs.Count;
        Switcher = Switcher with { Index = (Switcher.Index + step + count) % count };
        Notify();
    }

    public void CommitSwitcher(bool select = true)
    {
        if (Switcher is not { } state) return;
        Switcher = null;
        if (select) Select(state.Tabs[state.Index]);
        else Notify();
    }

    /// O motor só desenha páginas visíveis: a imagem é feita enquanto a aba está na tela.
    public async void RefreshPreview(Tab tab)
    {
        if (!IsShowing(tab) || tab.View?.CoreWebView2 is not { } core) return;
        try
        {
            using var stream = new MemoryStream();
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, stream);
            tab.Preview = Images.Decode(stream.ToArray(), 320);
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ObjectDisposedException)
        {
            // A página fechou ou se escondeu no meio: fica a imagem anterior.
        }
    }

    // MARK: Página da tela

    /// Abre o endereço na aba da tela ou, sem ela, em uma nova.
    public void Navigate(string url)
    {
        if (SelectedTab is { } tab) Navigate(url, tab);
        else NewTab(url);
    }

    public void Navigate(string url, Tab tab)
    {
        tab.Url = url;
        tab.Problem = TabProblem.None;
        if (tab.View is null) Show(tab);
        else tab.View.CoreWebView2?.Navigate(url); // Ainda carregando: Wake navega para tab.Url.
    }

    /// Carrega a aba, se preciso, esteja ela na lista ou na janela rápida.
    void Show(Tab tab)
    {
        if (LittleOf(tab) is { } little) _ = Wake(tab, little.Space);
        else ShowSelected();
    }

    public void Reload() { if (SelectedTab is { } tab) Reload(tab); }

    /// Recarrega a aba, recriando a página se ela não tiver como se recuperar.
    public void Reload(Tab tab, bool ignoreCache = false)
    {
        var isStuck = tab.Problem == TabProblem.Unresponsive;
        tab.Problem = TabProblem.None;
        // Uma página travada não atende ao pedido de recarregar.
        if (isStuck) Release(tab);
        if (tab.View is null) Show(tab);
        else if (ignoreCache) _ = tab.View.CoreWebView2?.CallDevToolsProtocolMethodAsync("Page.reload", "{\"ignoreCache\":true}");
        else tab.View.CoreWebView2?.Reload();
    }

    // MARK: Busca na página

    public void StartFinding(Tab tab)
    {
        StopFinding();
        FindingTab = tab;
        FindStatus = "";
        Notify();
    }

    public void StopFinding()
    {
        if (!IsFinding) return;
        FindingTab = null;
        FindStatus = "";
        foreach (var tab in OwnTabs.Where(t => t.FoundText != null))
        {
            tab.FoundText = null;
            tab.View?.CoreWebView2?.Find.Stop();
        }
        Notify();
    }

    public async void Find(Tab tab, bool backwards = false)
    {
        if (tab.View?.CoreWebView2 is not { } core || FindText.Length == 0) return;
        if (tab.FoundText == FindText)
        {
            if (backwards) core.Find.FindPrevious();
            else core.Find.FindNext();
            return;
        }
        tab.FoundText = FindText;
        core.Find.Stop();
        var options = core.Environment.CreateFindOptions();
        options.FindTerm = FindText;
        options.ShouldHighlightAllMatches = true;
        options.SuppressDefaultFindDialog = true;
        await core.Find.StartAsync(options);
        UpdateFindStatus(tab);
    }

    public void UpdateFindStatus(Tab tab)
    {
        if (!IsFinding || tab.FoundText is null || tab.View?.CoreWebView2 is not { } core) return;
        var status = core.Find.MatchCount <= 0 ? "Nada encontrado" : $"{Math.Max(1, core.Find.ActiveMatchIndex)} de {core.Find.MatchCount}";
        if (status == FindStatus) return;
        FindStatus = status;
        Changed?.Invoke();
    }

    // MARK: Bloqueador

    public async void ToggleBlocker()
    {
        Prefs.BlockerEnabled = !Prefs.BlockerEnabled;
        foreach (var tab in AllTabs)
            if (tab.View?.CoreWebView2 is { } core) Blocker.Apply(core);
        Notify();
        Reload();
        await Blocker.UpdateIfNeeded();
    }

    /// Liga ou desliga o bloqueador só no site da aba.
    public void ToggleBlocker(Tab tab)
    {
        if (tab.Host is not { } host) return;
        Blocker.ToggleAllowed(host, IsPrivate(tab));
        Notify();
        Reload(tab);
    }

    // MARK: Janela rápida

    /// Usa os logins do perfil da aba de origem ou, sem ela, do perfil atual. Sem endereço, abre pedindo um.
    public void OpenLittle(string? url = null, Tab? from = null) =>
        PresentLittle(new Tab { Url = url, Title = Tab.HostOf(url) ?? "Nova aba", Owner = this }, (from is null ? null : SpaceOf(from)) ?? CurrentSpace);

    Task<CoreWebView2?> PresentLittle(Tab tab, Space space, bool wakes = false)
    {
        var little = new Little(tab, space);
        littles.Add(little);
        LittleOpened?.Invoke(little);
        return tab.Url != null || wakes ? Wake(tab, space) : Task.FromResult<CoreWebView2?>(null);
    }

    /// Vira uma aba do perfil. Se os logins forem os mesmos, a página continua como está.
    public void MoveLittle(Little little, Space target)
    {
        if (little.Space.IsPrivate != target.IsPrivate || little.Tab.Url is null) return;
        var tab = little.Tab;
        if (ProfileName(little.Space) != ProfileName(target)) Release(tab);
        // A página muda de janela antes de a rápida fechar: senão iria embora com ela.
        // Com o motor ainda abrindo, ela não está em nenhuma das duas: Wake a entrega depois.
        var view = tab.View?.CoreWebView2 is null ? null : tab.View;
        if (view != null) ViewReleased?.Invoke(tab, view);
        littles.Remove(little);
        target.Tabs.Add(tab);
        if (view != null) ViewReady?.Invoke(tab, view);
        LittleClosed?.Invoke(little);
        Select(tab);
        MainWindowNeeded?.Invoke();
    }

    /// A janela rápida fechou. Fora da lista, a página já foi para um perfil e continua viva.
    public void LittleDidClose(Little little)
    {
        if (!littles.Contains(little)) return;
        if (little.IsRemembered) RememberClosed(little.Tab, little.Space);
        littles.Remove(little);
        Release(little.Tab);
    }

    // MARK: Páginas

    /// Mostra a aba escolhida (carregando-a, se preciso). A janela esconde as outras.
    void ShowSelected()
    {
        foreach (var tab in new[] { SelectedTab, SplitPartner })
        {
            if (tab is null) continue;
            tab.LastActive = DateTime.UtcNow;
            tab.IsSuspended = false; // O motor acorda a página sozinho quando ela aparece.
            if (tab.View is null) _ = Wake(tab, CurrentSpace);
        }
        Notify();
        foreach (var other in OwnTabs) SetMemoryTarget(other);
        if (SelectedTab is { IsLoading: false } shown) RefreshPreviewSoon(shown);
    }

    async void RefreshPreviewSoon(Tab tab)
    {
        await Task.Delay(700);
        RefreshPreview(tab);
    }

    /// Abas escondidas pedem ao motor para gastar menos memória.
    void SetMemoryTarget(Tab tab)
    {
        if (tab.View?.CoreWebView2 is { } core)
            core.MemoryUsageTargetLevel = IsShowing(tab)
                ? CoreWebView2MemoryUsageTargetLevel.Normal
                : CoreWebView2MemoryUsageTargetLevel.Low;
    }

    public Task<CoreWebView2Environment> Engine => shared.Environment ??= OpenEngine();

    static Task<CoreWebView2Environment> OpenEngine()
    {
        ForgetCrashes();
        return CoreWebView2Environment.CreateAsync(null, Storage.EngineFolder, new CoreWebView2EnvironmentOptions
        {
            AreBrowserExtensionsEnabled = true,
            // O retrato de uma queda leva pedaços da memória da página, como senhas digitadas: não vai para a Microsoft.
            IsCustomCrashReportingEnabled = true,
        });
    }

    /// Os retratos de quedas anteriores também não ficam no disco.
    static void ForgetCrashes()
    {
        var folder = Path.Combine(Storage.EngineFolder, "EBWebView", "Crashpad", "reports");
        if (!Directory.Exists(folder)) return;
        foreach (var file in Directory.GetFiles(folder, "*.dmp"))
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Ainda em uso: sai na próxima vez.
            }
        }
    }

    /// Liga uma WebView2 ao motor, com os cookies e o tema do perfil.
    public async Task CreateEngine(WebView2 view, Space space)
    {
        var env = await Engine;
        var options = env.CreateCoreWebView2ControllerOptions();
        // Perfis com logins próprios têm cookies e dados separados; os outros dividem o padrão.
        if (ProfileName(space) is { } name) options.ProfileName = name;
        options.IsInPrivateModeEnabled = space.IsPrivate;
        await view.EnsureCoreWebView2Async(env, options);
        var profile = view.CoreWebView2.Profile;
        profile.PreferredColorScheme = ColorScheme;
        view.CoreWebView2.Settings.AreHostObjectsAllowed = false;
        profile.IsPasswordAutosaveEnabled = false;
        profile.IsGeneralAutofillEnabled = Prefs.SavesForms && !space.IsPrivate;
        if (space.IsPrivate) return;
        // Antes da primeira página: apagar depois levaria junto o voltar e avançar das abas abertas.
        if (!shared.Cleaned.TryGetValue(profile.ProfileName, out var cleaning))
            shared.Cleaned[profile.ProfileName] = cleaning = ForgetRecords(profile);
        await cleaning;
    }

    /// Além do histórico do Brisa, que é cifrado, o motor mantém listas próprias de páginas e downloads, e os
    /// dados de formulários, em arquivos que qualquer programa lê.
    async Task ForgetRecords(CoreWebView2Profile profile)
    {
        var kinds = CoreWebView2BrowsingDataKinds.BrowsingHistory | CoreWebView2BrowsingDataKinds.DownloadHistory;
        if (!Prefs.SavesForms) kinds |= CoreWebView2BrowsingDataKinds.GeneralAutofill;
        try
        {
            await profile.ClearBrowsingDataAsync(kinds);
        }
        catch (Exception e) when (e is COMException or InvalidOperationException)
        {
            // O motor fechou no meio: a próxima abertura limpa.
        }
    }

    /// O Brisa está fechando: o que o motor anotou agora não espera a próxima abertura. Sem resposta, fecha assim mesmo.
    public async Task ForgetVisits()
    {
        try
        {
            await Task.WhenAny(Task.WhenAll(LiveProfiles.Select(ForgetRecords)), Task.Delay(TimeSpan.FromSeconds(2)));
        }
        catch (Exception e) when (e is COMException or InvalidOperationException)
        {
            // Sem motor, não há o que limpar.
        }
    }

    /// Liga ou desliga o preenchimento de formulários. Desligar apaga o que já estava guardado.
    public void SetSavesForms(bool isOn)
    {
        Prefs.SavesForms = isOn;
        // Os perfis fechados agora são limpos ao abrir.
        shared.Cleaned.Clear();
        foreach (var profile in LiveProfiles)
        {
            profile.IsGeneralAutofillEnabled = isOn;
            shared.Cleaned[profile.ProfileName] = isOn ? Task.CompletedTask : ForgetForms(profile);
        }
    }

    /// Só os formulários: com páginas abertas, apagar as visitas levaria o voltar e avançar delas.
    static async Task ForgetForms(CoreWebView2Profile profile)
    {
        try
        {
            await profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.GeneralAutofill);
        }
        catch (Exception e) when (e is COMException or InvalidOperationException)
        {
            // O perfil fechou no meio: a próxima abertura limpa.
        }
    }

    async Task<CoreWebView2?> Wake(Tab tab, Space space)
    {
        var view = new WebView2();
        tab.View = view;
        tab.IsSuspended = false;
        tab.LastActive = DateTime.UtcNow;
        tab.Problem = TabProblem.None;
        ViewCreated?.Invoke(tab, view);
        try
        {
            await CreateEngine(view, space);
            // Antes da primeira página, para ela já nascer com as extensões.
            if (!space.IsPrivate) await Extensions.Prepare(view.CoreWebView2.Profile);
            if (tab.View == view) await webDelegate.Attach(tab, space, view);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            shared.Environment = null;
            if (tab.View == view) Release(tab);
            ShowMessage("Falta o WebView2 Runtime, da Microsoft. Baixe em https://go.microsoft.com/fwlink/p/?LinkId=2124703");
            return null;
        }
        catch (Exception) when (tab.View != view)
        {
            return null; // A aba foi fechada enquanto carregava.
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException or NotImplementedException)
        {
            Release(tab);
            tab.Problem = TabProblem.Crashed;
            ShowMessage($"Não foi possível abrir a página: {e.Message}");
            return null;
        }
        if (tab.View != view) return null;

        // A aba pode ter mudado de janela enquanto o motor abria.
        var owner = tab.Owner ?? this;
        owner.ViewReady?.Invoke(tab, view);
        owner.SetMemoryTarget(tab);
        var core = view.CoreWebView2;
        if (tab.Url is { } url)
        {
            try
            {
                core.Navigate(url);
            }
            catch (ArgumentException)
            {
                // Endereço que o motor não entende: a aba fica em branco em vez de derrubar o app.
            }
        }
        return core;
    }

    void Release(Tab tab)
    {
        tab.IsLoading = tab.CanGoBack = tab.CanGoForward = false;
        tab.IsSuspended = false;
        tab.FoundText = null;
        if (tab.View is not { } view) return;
        tab.View = null;
        (tab.Owner ?? this).ViewReleased?.Invoke(tab, view);
        view.Dispose();
    }

    public void SetFullScreen(Tab tab, bool isOn) => FullScreenChanged?.Invoke(tab, isOn);

    /// Pop-ups e links com target=_blank viram uma aba ao lado da de origem, ainda ligada a ela:
    /// logins em pop-up continuam funcionando.
    public async void OpenPopup(Tab opener, Space space, CoreWebView2NewWindowRequestedEventArgs e)
    {
        var deferral = e.GetDeferral();
        var tab = new Tab { Title = Tab.HostOf(e.Uri) ?? e.Uri, Opener = opener, Owner = this };
        Task<CoreWebView2?> loading;
        if (LittleOf(opener) != null) loading = PresentLittle(tab, space, wakes: true);
        else
        {
            space.Tabs.Insert(space.Tabs.IndexOf(opener) + 1, tab);
            loading = Wake(tab, space); // Sem Url: a WebView2 do pop-up não pode navegar antes.
            if (IsShowing(opener)) Select(tab);
            else Notify();
        }
        if (await loading is { } core) e.NewWindow = core;
        e.Handled = true;
        deferral.Complete();
    }

    /// O processo principal do motor caiu e levou as páginas junto: esta só volta em uma WebView2 nova.
    public void EngineExited(Tab tab, WebView2 view)
    {
        if (tab.View != view) return;
        shared.Environment = null;
        Extensions.Forget();
        Release(tab);
        tab.Problem = TabProblem.Crashed;
    }

    // MARK: Suspensão

    /// As que podem enviar notificações continuam ativas, a não ser que falte memória ou a pessoa peça.
    async void SuspendIdleTabs()
    {
        if (Prefs.SuspendMinutes == 0) return;
        var deadline = DateTime.UtcNow.AddMinutes(-Prefs.SuspendMinutes);
        foreach (var tab in OwnTabs.Where(t => t.LastActive < deadline).ToList())
            if (!await MayNotify(tab)) SuspendIfSafe(tab);
    }

    public void SuspendAllBackgroundTabs()
    {
        foreach (var tab in OwnTabs.ToList()) SuspendIfSafe(tab);
    }

    /// Não suspende a aba visível, nem as que tocam mídia, usam câmera/microfone ou aguardam um pop-up
    /// de login. Formulários preenchidos não correm risco: o motor congela a página sem descarregá-la.
    async void SuspendIfSafe(Tab tab)
    {
        if (tab.View?.CoreWebView2 is not { } core || tab.IsSuspended || tab.IsLoading || IsShowing(tab)
            || tab.UsesCapture || core.IsDocumentPlayingAudio
            || AllTabs.Any(t => t.Opener == tab && t.View != null)) return;
        try
        {
            if (await core.TrySuspendAsync() && !IsShowing(tab)) tab.IsSuspended = true;
        }
        catch (Exception e) when (e is COMException or InvalidOperationException)
        {
            // A página voltou à tela ou fechou no meio do pedido.
        }
    }

    // MARK: Importar e exportar

    /// Os links entram no perfil com esse nome, criado se preciso. Os que ele já tem
    /// são ignorados, então repetir a importação não duplica nada.
    public void ImportLinks(IEnumerable<string> links, string name)
    {
        var space = session.Spaces.Find(s => s.Name == name && !s.IsPrivate);
        if (space is null)
        {
            space = new Space { Name = name, Color = FreeColor(), Symbol = Space.Symbols[session.Spaces.Count % Space.Symbols.Length] };
            session.Spaces.Add(space);
        }
        var known = space.Tabs.SelectMany(t => new[] { t.Url, t.HomeUrl }).ToHashSet();
        foreach (var link in links.Where(l => !known.Contains(l)))
            space.Tabs.Add(new Tab { Url = link, Title = Tab.HostOf(link) ?? link, Owner = this });
        // Remove o perfil inicial se ele ainda estiver vazio.
        session.Spaces.RemoveAll(s => s.Tabs.Count == 0 && !s.IsPrivate && s.Name == "Pessoal" && s != space);
        foreach (var window in shared.Windows)
            if (!session.Spaces.Contains(window.current)) window.current = space;
        SelectSpace(space);
    }

    /// Lista de perfis e abas em Markdown, para guardar ou levar a outro navegador.
    public string ExportMarkdown() => string.Join("\n\n", session.Spaces.Where(s => !s.IsPrivate).Select(s =>
        $"## {s.Name}\n\n" + string.Join("\n", s.Tabs.Where(t => t.Url != null)
            .Select(t => $"- {(t.IsPinned ? "📌 " : "")}{t.MarkdownLink}")))) + "\n";

    CoreWebView2PreferredColorScheme ColorScheme => Prefs.Theme switch
    {
        Theme.Light => CoreWebView2PreferredColorScheme.Light,
        Theme.Dark => CoreWebView2PreferredColorScheme.Dark,
        _ => CoreWebView2PreferredColorScheme.Auto,
    };

    /// O tema mudou nos Ajustes: as páginas abertas acompanham.
    public void ApplyThemeToPages()
    {
        foreach (var tab in AllTabs)
            if (tab.View?.CoreWebView2 is { } core) core.Profile.PreferredColorScheme = ColorScheme;
    }

    /// Perfis abertos agora, um de cada, para as extensões. O anônimo fica de fora.
    public List<CoreWebView2Profile> LiveProfiles => [.. AllTabs.Where(t => !IsPrivate(t))
        .Select(t => t.View?.CoreWebView2?.Profile).OfType<CoreWebView2Profile>().DistinctBy(p => p.ProfileName)];

    /// Uma parte de fora do estado (extensões, preferências) mudou o que a janela mostra.
    public void Refresh() => Notify();
}
