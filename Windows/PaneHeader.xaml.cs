using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Brisa;

/// Barra de navegação, avisos e busca de uma página, na janela principal e na rápida.
partial class PaneHeader : UserControl
{
    BrowserStore store = null!;
    Action editAddress = () => { };
    /// Mostra ou esconde as abas; só a página da esquerda tem esse botão.
    Action? toggleTabs;
    Action<SettingsPane> openSettings = _ => { };
    Tab? tab;
    bool isFinding;

    /// Onde o clique no endereço começou.
    Point? addressPress;

    public PaneHeader()
    {
        InitializeComponent();
        // O endereço ocupa quase toda a linha: arrastá-lo leva a janela, como uma barra de título.
        AddressButton.PreviewMouseLeftButtonDown += (_, e) => addressPress = e.GetPosition(this);
        AddressButton.PreviewMouseLeftButtonUp += (_, _) => addressPress = null;
        AddressButton.PreviewMouseMove += (_, e) =>
        {
            if (addressPress is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var move = e.GetPosition(this) - start;
            if (Math.Abs(move.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(move.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            addressPress = null;
            AddressButton.ReleaseMouseCapture();
            WindowFrame.Drag(Window.GetWindow(this)!);
        };
    }

    public void Setup(BrowserStore owner, Action onEditAddress, Action<SettingsPane> onSettings, Action? onToggleTabs = null, UIElement? extra = null)
    {
        store = owner;
        editAddress = onEditAddress;
        openSettings = onSettings;
        toggleTabs = onToggleTabs;
        if (onToggleTabs != null) TabsButton.Visibility = Visibility.Visible;
        if (extra != null) Extra.Children.Add(extra);
    }

    public bool ShowsToolbar { set => Toolbar.Visibility = value ? Visibility.Visible : Visibility.Collapsed; }

    /// Espaço no fim da linha para os botões da janela.
    public double EndRoom { set => Toolbar.Margin = new(0, 0, value, 0); }

    /// Atualiza tudo com a aba dada. `finds` liga a barra de busca.
    public void Show(Tab? shown, bool finds)
    {
        if (tab != shown)
        {
            if (tab != null) tab.PropertyChanged -= OnTabChanged;
            tab = shown;
            if (tab != null) tab.PropertyChanged += OnTabChanged;
            DataContext = tab;
        }
        if (toggleTabs != null)
            TabsButton.ToolTip = store.Prefs.TabsVisible ? "Modo foco (Ctrl+S)" : "Mostrar abas (Ctrl+S)";
        ShowAddress();
        ShowLoading();
        ShowProblem();
        ShowShield();
        ShowExtensions();
        ShowFind(finds && tab != null);
    }

    void OnTabChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(Tab.Url):
                ShowAddress();
                ShowShield();
                break;
            case nameof(Tab.IsSecure):
                ShowAddress();
                break;
            case nameof(Tab.IsLoading):
                ShowLoading();
                break;
            case nameof(Tab.Problem):
                ShowProblem();
                break;
        }
    }

    // MARK: Endereço

    void ShowAddress()
    {
        var url = tab?.Url;
        AddressButton.ToolTip = url;
        // Sem cadeado quando a página segura carregou algo por conexão insegura.
        var isSafe = url?.StartsWith("https:", StringComparison.OrdinalIgnoreCase) == true && tab!.IsSecure;
        LockIcon.Visibility = isSafe ? Visibility.Visible : Visibility.Collapsed;
        InsecureText.Visibility = url?.StartsWith("http:", StringComparison.OrdinalIgnoreCase) == true ? Visibility.Visible : Visibility.Collapsed;
        FitAddress();
    }

    void OnAddressResized(object sender, SizeChangedEventArgs e) => FitAddress();

    /// Sem espaço, corta o começo: o dono do site está no fim do domínio ("google.com.golpe.com" é de golpe.com).
    void FitAddress()
    {
        var host = tab?.Host;
        var text = host ?? tab?.Url ?? "Digite um endereço";
        var room = AddressArea.ActualWidth
                   - (LockIcon.IsVisible ? 18 : 0) - (InsecureText.IsVisible ? 72 : 0);
        AddressText.Text = text;
        AddressText.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        if (room <= 0 || AddressText.DesiredSize.Width <= room) return;
        var kept = Math.Max(1, (int)(text.Length * room / AddressText.DesiredSize.Width) - 2);
        AddressText.Text = kept >= text.Length ? text : host is null ? text[..kept] + "…" : "…" + text[^kept..];
    }

    void OnAddress(object sender, RoutedEventArgs e) => editAddress();

    // MARK: Navegação

    void ShowLoading()
    {
        var isLoading = tab?.IsLoading == true;
        ReloadButton.Content = isLoading ? "\uE711" : "\uE72C";
        ReloadButton.ToolTip = isLoading ? "Parar (Ctrl+.)" : "Recarregar (F5)";
        System.Windows.Automation.AutomationProperties.SetName(ReloadButton, isLoading ? "Parar" : "Recarregar");
        Progress.Visibility = isLoading ? Visibility.Visible : Visibility.Hidden;
        // Parada, a animação da barra ainda gastaria processador.
        Progress.IsIndeterminate = isLoading;
        if (tab != null && store.SpaceOf(tab) is { } space) Progress.Foreground = space.Brush;
    }

    void OnToggleTabs(object sender, RoutedEventArgs e) => toggleTabs?.Invoke();
    void OnBack(object sender, RoutedEventArgs e) => tab?.View?.CoreWebView2?.GoBack();
    void OnForward(object sender, RoutedEventArgs e) => tab?.View?.CoreWebView2?.GoForward();
    void OnReload(object sender, RoutedEventArgs e) { if (tab != null) store.Reload(tab); }

    void OnReloadOrStop(object sender, RoutedEventArgs e)
    {
        if (tab is null) return;
        if (tab.IsLoading) tab.View?.CoreWebView2?.Stop();
        else store.Reload(tab);
    }

    // MARK: Avisos

    /// Página que caiu ou travou: avisa e oferece recarregar.
    void ShowProblem()
    {
        var problem = tab?.Problem ?? TabProblem.None;
        ProblemBar.Visibility = problem == TabProblem.None ? Visibility.Collapsed : Visibility.Visible;
        ProblemText.Text = problem == TabProblem.Unresponsive
            ? "Esta página não está respondendo."
            : "Esta página parou de funcionar.";
        WaitButton.Visibility = problem == TabProblem.Unresponsive ? Visibility.Visible : Visibility.Collapsed;
    }

    void OnWait(object sender, RoutedEventArgs e)
    {
        // Se a página continuar travada, o motor avisa de novo em alguns segundos.
        if (tab != null) tab.Problem = TabProblem.None;
    }

    // MARK: Bloqueador e extensões

    void ShowShield()
    {
        var host = store.Prefs.BlockerEnabled ? tab?.Host : null;
        ShieldButton.Visibility = host is null ? Visibility.Collapsed : Visibility.Visible;
        if (host is null) return;
        var isAllowed = store.Blocker.IsAllowed(host, store.IsPrivate(tab!));
        ShieldButton.Content = "\uEA18";
        ShieldButton.Opacity = isAllowed ? 0.4 : 1;
        ShieldButton.ToolTip = isAllowed ? $"Bloquear anúncios em {host}" : $"Permitir anúncios em {host}";
        System.Windows.Automation.AutomationProperties.SetName(ShieldButton, (string)ShieldButton.ToolTip);
    }

    void OnShield(object sender, RoutedEventArgs e) { if (tab != null) store.ToggleBlocker(tab); }

    /// Ícones das extensões, ao lado do endereço. Clicar abre o popup da extensão.
    void ShowExtensions()
    {
        ExtensionButtons.Children.Clear();
        if (tab is null || store.SpaceOf(tab) is not { IsPrivate: false } space) return;
        foreach (var item in store.Extensions.Installed.Where(i => i is { IsEnabled: true, Info: not null, Problem: null }))
        {
            var info = item.Info!;
            Button? button = null;
            button = Ui.IconButton("\uEA86", info.Name, () => ExtensionManager.OpenPopup(item, store, space, button!));
            if (info.Icon != null)
            {
                button.ContentTemplate = null;
                button.Content = new Image { Source = info.Icon, Width = 16, Height = 16 };
            }
            // Sem popup não há o que abrir: o WebView2 não entrega o clique à extensão.
            button.IsEnabled = info.PopupPage != null;
            ToolTipService.SetShowOnDisabled(button, true);

            var menu = new ContextMenu();
            if (info.OptionsPage != null) menu.Items.Add(Ui.Item($"Opções de {info.Name}", () => ExtensionManager.OpenOptions(item, store)));
            menu.Items.Add(Ui.Item("Gerenciar extensões…", () => openSettings(SettingsPane.Extensions)));
            Ui.Watch(menu);
            button.ContextMenu = menu;
            ContextMenuService.SetShowOnDisabled(button, true);
            ExtensionButtons.Children.Add(button);
        }
    }

    // MARK: Busca

    void ShowFind(bool isOn)
    {
        FindStatus.Text = store.FindStatus;
        if (isOn == isFinding) return;
        isFinding = isOn;
        FindBar.Visibility = isOn ? Visibility.Visible : Visibility.Collapsed;
        if (!isOn) return;
        FindField.Text = store.FindText;
        FocusFind();
    }

    /// Ctrl+F com a barra já aberta volta para ela.
    public void FocusFind() => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
    {
        FindField.Focus();
        Keyboard.Focus(FindField);
        FindField.SelectAll();
    });

    void OnFindTextChanged(object sender, TextChangedEventArgs e) => store.FindText = FindField.Text;

    void OnFindKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) CloseFind();
        else if (e.Key == Key.Enter) Find(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        else return;
        e.Handled = true;
    }

    void Find(bool backwards) { if (tab != null) store.Find(tab, backwards); }

    void OnFindPrevious(object sender, RoutedEventArgs e) => Find(backwards: true);
    void OnFindNext(object sender, RoutedEventArgs e) => Find(backwards: false);
    void OnCloseFind(object sender, RoutedEventArgs e) => CloseFind();

    void CloseFind()
    {
        store.StopFinding();
        tab?.View?.Focus();
    }
}
