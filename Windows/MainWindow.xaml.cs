using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Wpf;

namespace Brisa;

/// Só a interface: o que acontece com perfis e abas é decidido no BrowserStore.
public partial class MainWindow : Window
{
    const double Gap = 8, Corner = 10;

    readonly Preferences prefs;
    readonly BrowserStore store;
    readonly Updater updater;
    readonly SidebarView sidebar;
    readonly TopTabBar topTabs;
    readonly FullScreen fullScreen;
    /// Olha o mouse no modo foco: sobre a página, que é uma janela à parte, o WPF não o vê.
    readonly DispatcherTimer peekTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    /// Olha o Ctrl enquanto as abas recentes estão na tela: soltá-lo na página não chega aqui.
    readonly DispatcherTimer controlTimer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    SwitcherWindow? switcher;
    CommandBar? commandBar;
    SettingsWindow? settings;
    /// Aba cujos dados estão na tela.
    Tab? shownTab;
    /// Aba que pediu a tela inteira para um vídeo ou jogo.
    Tab? fullScreenTab;
    /// Quem pediu para fechar a janela foi a pessoa, e não uma página.
    bool canClose;
    double swipe;
    DateTime lastSwipe;
    /// Distância entre o mouse e a borda da barra lateral, e a largura em que ela está sendo solta.
    double gripOffset;
    double? grippedWidth;

    internal Commands Commands { get; }

    /// `origin` é a janela de onde saiu a aba que abre esta; sem ela, é a primeira do Brisa.
    public MainWindow(Preferences prefs, MainWindow? origin = null)
    {
        InitializeComponent();
        this.prefs = prefs;
        store = origin is null ? new BrowserStore(prefs) : new BrowserStore(origin.store);
        updater = origin?.updater ?? new();
        Commands = new(store, this);
        fullScreen = new(this);
        _ = new WindowFrame(this, Buttons);
        sidebar = new(store, this);
        topTabs = new(store, this);
        LeftHeader.Setup(store, () => EditAddress(LeftHeader.DataContext as Tab), OpenSettings,
             onToggleTabs: () => prefs.TabsVisible = !prefs.TabsVisible);
        RightHeader.Setup(store, () => EditAddress(RightHeader.DataContext as Tab), OpenSettings);

        store.ViewCreated += OnViewCreated;
        store.ViewReady += OnViewReady;
        store.ViewReleased += OnViewReleased;
        store.Changed += ShowSelection;
        store.LittleOpened += little => new LittleWindow(store, this, little).Show();
        store.LittleClosed += little => LittleOf(little.Tab)?.Close();
        store.FullScreenChanged += OnPageFullScreen;
        store.MainWindowNeeded += BringToFront;
        store.LittleNeeded += little => LittleOf(little.Tab)?.BringToFront();
        store.ApartRequested += OpenApart;
        // Fora do evento: a aba que saiu ainda está sendo entregue à outra janela.
        store.Emptied += () => Dispatcher.BeginInvoke(() => { if (store.IsEmpty) CloseNow(); });
        store.ShowMessage = message => Dialogs.Show("Brisa", message);
        store.IsDragAway = IsDragAway;
        store.Extensions.Changed += ShowSelection;
        prefs.PropertyChanged += OnPreferenceChanged;

        PreviewKeyDown += Commands.OnKey;
        Deactivated += (_, _) => peekTimer.Stop();
        Activated += (_, _) =>
        {
            peekTimer.IsEnabled = !prefs.TabsVisible;
            // Links de outros programas e avisos vão para a janela usada por último.
            Application.Current.MainWindow = this;
        };
        peekTimer.Tick += (_, _) => UpdatePeek();
        controlTimer.Tick += (_, _) => { if (!Native.IsControlDown) store.CommitSwitcher(); };
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnWindowsPreferenceChanged;
        Application.Current.Deactivated += OnAppDeactivated;
        Application.Current.SessionEnding += OnSessionEnding;

        sidebar.Width = prefs.SidebarWidth;
        Root.SizeChanged += (_, _) => FitSidebar();
        // O lugar das outras janelas é escolhido por quem as abre.
        if (origin is null) RestorePlace();
        PlaceTabs();
    }

    void OnAppDeactivated(object? sender, EventArgs e) => store.CommitSwitcher();

    void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        // O Windows está desligando: não há tempo para perguntas.
        canClose = true;
        store.SaveAll();
    }

    void RestorePlace()
    {
        if (!Native.Restore(this, prefs.WindowBounds)) WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (prefs.IsMaximized) WindowState = WindowState.Maximized;
    }

    /// Chamado com a janela já na tela, para as páginas terem onde nascer.
    public void Start()
    {
        WarnAboutDownloads();
        store.Start();
        updater.Start(prefs, Quit);
        if (store.SelectedTab is null) OpenCommand(CommandMode.NewTab);
    }

    /// Um programa carrega as DLLs que estiverem na pasta dele: em Downloads, um site poderia pôr uma lá.
    void WarnAboutDownloads()
    {
        if (prefs.WarnedAboutDownloads || !Native.RunsFromDownloads) return;
        prefs.WarnedAboutDownloads = true;
        prefs.Save();
        Dialogs.Show("Mova o Brisa para outra pasta",
            "O Brisa.exe está em Downloads, onde os sites salvam arquivos, e um arquivo malicioso ao lado dele poderia ser aberto junto. "
            + "Feche o Brisa e mova o Brisa.exe para uma pasta só dele, por exemplo dentro de Documentos. Suas abas e logins continuam os mesmos.");
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ((HwndSource)PresentationSource.FromVisual(this)!).AddHook(OnWindowMessage);
        PaintWindow();
    }

    static LittleWindow? LittleOf(Tab tab) => Application.Current.Windows.OfType<LittleWindow>().FirstOrDefault(w => w.Little.Tab == tab);

    // MARK: Páginas

    void OnViewCreated(Tab tab, WebView2 view)
    {
        // Menus do WPF não sabem de cliques na página.
        view.GotFocus += (_, _) => Ui.CloseMenu();
        // Toda página nasce no berçário, mesmo a da janela rápida: o motor a prende à janela em que
        // nasceu, e ela morreria com a rápida ao ser levada para um perfil.
        Nursery.Add(view);
    }

    void OnViewReady(Tab tab, WebView2 view)
    {
        OnViewReleased(tab, view);
        if (store.LittleOf(tab) != null && LittleOf(tab) is { } little)
        {
            little.Host(view);
            return;
        }
        view.Visibility = Visibility.Hidden;
        view.SizeChanged += OnPageResized;
        Grid.SetRow(view, 1);
        Pages.Children.Add(view);
        ShowSelection();
        if (tab == shownTab && IsActive && !store.IsFollowingFocus) FocusPage();
    }

    void OnViewReleased(Tab tab, WebView2 view)
    {
        view.SizeChanged -= OnPageResized;
        Nursery.Remove(view);
        Pages.Children.Remove(view);
        LittleOf(tab)?.Unhost(view);
    }

    void OnPageResized(object sender, SizeChangedEventArgs e) => Round((WebView2)sender);

    void Round(WebView2 view) => Native.Round(view, prefs.FloatingPage && fullScreenTab is null ? Corner : 0);

    /// Mostra o perfil e a aba escolhidos e esconde as outras páginas. Sem aba, oferece uma nova.
    void ShowSelection()
    {
        var space = store.CurrentSpace;
        var previous = shownTab;
        shownTab = store.SelectedTab;
        if (fullScreenTab != null && !store.IsShowing(fullScreenTab)) OnPageFullScreen(fullScreenTab, false);

        var pair = shownTab is null ? null : space.PairOf(shownTab);
        var left = pair?.Left ?? shownTab;
        LayOut(left, pair?.Right);
        LeftHeader.Show(left, store.FindingTab == left);
        RightHeader.Show(pair?.Right, store.FindingTab == pair?.Right);

        if (prefs.TabLayout == TabLayout.Sidebar) sidebar.Refresh();
        else topTabs.Refresh();
        ShowEmptyPage(space);
        PaintWindow();
        ShowSwitcher();
        Title = shownTab is null ? "Brisa" : $"{shownTab.Title} - Brisa";
        foreach (var little in Application.Current.Windows.OfType<LittleWindow>()) little.Refresh();

        if (shownTab == previous) return;
        if (previous != null) previous.PropertyChanged -= OnShownTabChanged;
        if (shownTab != null) shownTab.PropertyChanged += OnShownTabChanged;
        if (IsActive && !store.IsFollowingFocus) FocusPage();
    }

    void OnShownTabChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(Tab.Title):
                Title = $"{shownTab?.Title} - Brisa";
                break;
            case nameof(Tab.View) when shownTab?.View != null && IsActive:
                // A página acabou de nascer: aparece no lugar dela já com o teclado.
                Dispatcher.BeginInvoke(ShowSelection);
                Dispatcher.BeginInvoke(FocusPage);
                break;
        }
    }

    /// Põe cada página no lugar: uma só, ou duas com um espaço arrastável no meio.
    void LayOut(Tab? left, Tab? right)
    {
        var isSplit = right != null && fullScreenTab is null;
        if (isSplit && RightColumn.Width.Value == 0)
        {
            GapColumn.Width = new(Gap);
            LeftColumn.Width = RightColumn.Width = new(1, GridUnitType.Star);
        }
        else if (!isSplit)
        {
            LeftColumn.Width = new(1, GridUnitType.Star);
            GapColumn.Width = RightColumn.Width = new(0);
        }
        // Nenhuma das páginas some ao arrastar o meio.
        LeftColumn.MinWidth = isSplit ? 160 : 0;
        // A da direita divide a linha com os botões da janela.
        RightColumn.MinWidth = isSplit ? 240 : 0;
        Splitter.Visibility = isSplit ? Visibility.Visible : Visibility.Collapsed;

        var isAlone = fullScreenTab != null;
        LeftHeader.Visibility = isAlone || left is null ? Visibility.Collapsed : Visibility.Visible;
        RightHeader.Visibility = isSplit ? Visibility.Visible : Visibility.Collapsed;
        LeftHeader.ShowsToolbar = RightHeader.ShowsToolbar = prefs.ShowsToolbar;

        var margin = prefs.FloatingPage && !isAlone ? Gap : 0;
        var hasTop = prefs is { TabsVisible: true, TabLayout: TabLayout.Top };
        var hasSide = prefs is { TabsVisible: true, TabLayout: TabLayout.Sidebar };
        // Os botões da janela ficam na linha das abas do topo ou na do endereço; sem as duas, ganham uma só deles.
        const double strip = 32;
        var showsButtons = !fullScreen.IsOn;
        var hasStrip = showsButtons && !hasTop && !prefs.ShowsToolbar;
        Buttons.Visibility = showsButtons ? Visibility.Visible : Visibility.Collapsed;
        Buttons.Height = hasStrip ? strip : WindowFrame.Height;
        topTabs.EndRoom = showsButtons ? WindowButtons.TotalWidth : 0;
        var room = showsButtons && !hasTop ? WindowButtons.TotalWidth - Gap + 4 : 0;
        LeftHeader.EndRoom = isSplit ? 0 : room;
        RightHeader.EndRoom = room;
        SideGrip.Visibility = hasSide && !isAlone ? Visibility.Visible : Visibility.Collapsed;

        Pages.Margin = new(hasSide ? 0 : margin, hasStrip ? strip : hasTop || prefs.ShowsToolbar ? 0 : margin, margin, margin);
        LeftHeader.Margin = RightHeader.Margin = prefs.FloatingPage ? default : new(Gap, 0, Gap, 0);

        FocusFrame.Visibility = isSplit ? Visibility.Visible : Visibility.Collapsed;
        FocusFrame.BorderBrush = store.CurrentSpace.Brush;
        FocusFrame.CornerRadius = new(prefs.FloatingPage ? Corner + 2 : 0);
        Grid.SetColumn(FocusFrame, shownTab == right ? 2 : 0);

        foreach (var view in Pages.Children.OfType<WebView2>())
        {
            var isShown = isAlone ? view == fullScreenTab!.View : view == left?.View || (isSplit && view == right!.View);
            Grid.SetColumn(view, isSplit && view == right!.View ? 2 : 0);
            view.Margin = new(isSplit && isShown ? 2 : 0);
            view.Visibility = isShown ? Visibility.Visible : Visibility.Hidden;
            if (isShown) Round(view);
        }
    }

    void ShowEmptyPage(Space space)
    {
        EmptyPage.Visibility = shownTab is null ? Visibility.Visible : Visibility.Collapsed;
        if (shownTab != null) return;
        EmptyBadge.Content = Ui.Badge(space, 52);
        EmptyName.Text = space.Name;
        EmptyPrivate.Visibility = space.IsPrivate ? Visibility.Visible : Visibility.Collapsed;
    }

    void FocusPage()
    {
        if (commandBar != null || store.IsFinding) return;
        // Uma página ainda no berçário levaria o teclado para lá.
        if (shownTab?.View is { } view && Pages.Children.Contains(view)) view.Focus();
        else Root.Focus();
    }

    // MARK: Lugar das abas

    void PlaceTabs()
    {
        var isSidebar = prefs.TabLayout == TabLayout.Sidebar;
        Peek.IsOpen = false;
        SideSlot.Content = TopSlot.Content = PeekSlot.Content = null;
        var isVisible = prefs.TabsVisible && fullScreenTab is null;
        FrameworkElement tabs = isSidebar ? sidebar : topTabs;
        if (!isVisible) PeekSlot.Content = tabs;
        else
        {
            (isSidebar ? SideSlot : TopSlot).Content = tabs;
            if (IsLoaded && fullScreenTab is null) Ui.Appear(tabs, prefs, fromX: isSidebar ? -30 : 0, fromY: isSidebar ? 0 : -20);
        }
        peekTimer.IsEnabled = !prefs.TabsVisible && IsActive;
    }

    /// A janela pode ser pequena demais para a largura escolhida: a página nunca some.
    double SidebarWidthFor(double width) => Math.Clamp(width, Preferences.MinSidebarWidth,
        Math.Max(Preferences.MinSidebarWidth, Math.Min(Preferences.MaxSidebarWidth, Root.ActualWidth - 400)));

    void FitSidebar(bool animates = false)
    {
        if (grippedWidth != null || Root.ActualWidth == 0) return;
        var width = SidebarWidthFor(prefs.SidebarWidth);
        if (animates && prefs.Animates)
            sidebar.BeginAnimation(WidthProperty, new DoubleAnimation(sidebar.ActualWidth, width, TimeSpan.FromMilliseconds(200))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop,
            });
        sidebar.Width = width;
    }

    void OnGripStarted(object sender, DragStartedEventArgs e) => gripOffset = sidebar.ActualWidth - Mouse.GetPosition(Root).X;

    void OnGripMoved(object sender, DragDeltaEventArgs e)
    {
        grippedWidth = SidebarWidthFor(Mouse.GetPosition(Root).X + gripOffset);
        sidebar.BeginAnimation(WidthProperty, null);
        sidebar.Width = grippedWidth.Value;
    }

    /// Só no fim: cada mudança nos ajustes é gravada no disco.
    void OnGripReleased(object sender, DragCompletedEventArgs e)
    {
        if (grippedWidth is not { } width) return;
        grippedWidth = null;
        prefs.SidebarWidth = width;
    }

    void OnGripReset(object sender, MouseButtonEventArgs e)
    {
        grippedWidth = null;
        prefs.SidebarWidth = Preferences.DefaultSidebarWidth;
    }

    /// Modo foco: encostar o mouse na borda revela as abas; tirá-lo de cima delas as esconde.
    void UpdatePeek()
    {
        if (prefs.TabsVisible || fullScreenTab != null || WindowState == WindowState.Minimized) return;
        var isSidebar = prefs.TabLayout == TabLayout.Sidebar;
        var mouse = Native.CursorIn(Root);
        if (!Peek.IsOpen)
        {
            var isInside = mouse.X >= -1 && mouse.Y >= -1 && mouse.X <= Root.ActualWidth && mouse.Y <= Root.ActualHeight;
            if (!isInside || (isSidebar ? mouse.X : mouse.Y) > 7) return;
            // Em cima, a ponta direita é dos botões da janela.
            if (!isSidebar && mouse.X > Root.ActualWidth - WindowButtons.TotalWidth) return;
            PeekFrame.Background = WindowBrush(store.CurrentSpace);
            PeekFrame.Width = isSidebar ? sidebar.Width : Root.ActualWidth - WindowButtons.TotalWidth - 8;
            PeekFrame.Height = isSidebar ? Root.ActualHeight - 16 : topTabs.Height;
            Peek.PopupAnimation = prefs.Animates ? System.Windows.Controls.Primitives.PopupAnimation.Slide : System.Windows.Controls.Primitives.PopupAnimation.None;
            Peek.IsOpen = true;
            return;
        }
        var isOver = mouse.X >= -4 && mouse.Y >= -4 && mouse.X <= PeekFrame.Width + 12 && mouse.Y <= PeekFrame.Height + 12;
        var isBusy = Ui.OpenMenus > 0 || Native.IsMouseDown;
        if (!isOver && !isBusy) Peek.IsOpen = false;
    }

    internal Button MenuButton()
    {
        var button = Ui.IconButton("\uE712", "Menu (Alt+F)", () => { });
        button.VerticalAlignment = VerticalAlignment.Center;
        button.Click += (_, _) => Ui.Open(Commands.Menu(updater), button);
        return button;
    }

    /// Alt+F: funciona mesmo com as abas escondidas.
    internal void OpenMenu()
    {
        var menu = Commands.Menu(updater);
        Ui.Open(menu, Pages, System.Windows.Controls.Primitives.PlacementMode.Relative);
    }

    // MARK: Aparência

    void OnPreferenceChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(Preferences.TabLayout) or nameof(Preferences.TabsVisible):
                PlaceTabs();
                break;
            case nameof(Preferences.SidebarWidth):
                FitSidebar(animates: true);
                break;
            case nameof(Preferences.Theme):
                App.ApplyTheme(prefs);
                store.ApplyThemeToPages();
                break;
            case nameof(Preferences.SearchEngine):
                AddressParser.Engine = prefs.SearchEngine;
                break;
            case nameof(Preferences.HistoryDays):
                store.ExpireHistory();
                break;
        }
        ShowSelection();
    }

    /// O Windows trocou entre claro e escuro: a cor da janela é calculada, então precisa ser refeita.
    void OnWindowsPreferenceChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Background, ShowSelection);

    /// Fundo da janela, levemente tingido com a cor do perfil.
    internal Brush WindowBrush(Space space)
    {
        var (start, end) = WindowColors(space);
        return new LinearGradientBrush(start, end, new Point(0, 0), new Point(1, 1));
    }

    (Color Start, Color End) WindowColors(Space space)
    {
        var plain = TryFindResource("SolidBackgroundFillColorBase") as Color?
                    ?? (TryFindResource("SolidBackgroundFillColorBaseBrush") as SolidColorBrush)?.Color ?? SystemColors.WindowColor;
        if (!prefs.TintWindow && !space.IsPrivate) return (plain, plain);
        var tint = space.Tint;
        Color Mix(float amount) => Color.FromRgb(
            (byte)(plain.R + (tint.R - plain.R) * amount), (byte)(plain.G + (tint.G - plain.G) * amount), (byte)(plain.B + (tint.B - plain.B) * amount));
        return space.IsPrivate ? (Mix(0.6f), Mix(0.45f)) : (Mix(0.30f), Mix(0.14f));
    }

    void PaintWindow() => Background = WindowBrush(store.CurrentSpace);

    // MARK: Tela cheia

    internal void ToggleFullScreen()
    {
        fullScreen.Set(!fullScreen.IsOn);
        ShowSelection();
    }

    /// Estava em tela cheia antes de a página pedir?
    bool wasFullScreen;

    void OnPageFullScreen(Tab tab, bool isOn)
    {
        if (LittleOf(tab) is { } little)
        {
            little.SetPageFullScreen(isOn);
            return;
        }
        if (isOn == (fullScreenTab != null)) return;
        if (isOn) wasFullScreen = fullScreen.IsOn;
        fullScreenTab = isOn ? tab : null;
        fullScreen.Set(isOn || wasFullScreen);
        PlaceTabs();
        ShowSelection();
    }

    // MARK: Barra de comandos

    internal void OpenCommand(CommandMode mode, Tab? edited = null)
    {
        BringToFront();
        commandBar?.Close();
        Peek.IsOpen = false;
        var text = mode == CommandMode.EditAddress ? (edited ?? store.SelectedTab)?.Url ?? "" : "";
        var bar = commandBar = new CommandBar(store, this, mode, text);
        bar.Closed += (_, _) => { if (commandBar == bar) commandBar = null; };
        bar.Submitted += input =>
        {
            commandBar = null;
            if (AddressParser.Url(input) is { } url) Open(url, mode);
            FocusPage();
        };
        bar.Chosen += suggestion =>
        {
            commandBar = null;
            if (suggestion.Tab is { } tab)
            {
                store.Select(tab);
                // Em outra janela, é ela que fica com o teclado.
                if (tab.Owner != store) return;
            }
            else Open(suggestion.Entry!.Url, mode);
            FocusPage();
        };
        bar.Cancelled += () =>
        {
            commandBar = null;
            if (IsActive) FocusPage();
        };
        bar.Show();
    }

    void Open(string url, CommandMode mode)
    {
        if (mode == CommandMode.EditAddress) store.Navigate(url);
        else store.NewTab(url);
    }

    /// Ctrl+L, ou clique no endereço de uma das páginas divididas: ela passa a ser a escolhida.
    internal void EditAddress(Tab? pane = null)
    {
        if (pane != null && pane != store.SelectedTab) store.Select(pane);
        OpenCommand(store.SelectedTab is null ? CommandMode.NewTab : CommandMode.EditAddress);
    }

    internal void FocusFind() => (store.FindingTab == RightHeader.DataContext ? RightHeader : LeftHeader).FocusFind();

    void ShowSwitcher()
    {
        if (store.Switcher is { } state)
        {
            switcher ??= new SwitcherWindow(this);
            switcher.Show(state);
            controlTimer.Start();
            return;
        }
        controlTimer.Stop();
        switcher?.Close();
        switcher = null;
    }

    // MARK: Janelas

    internal void OpenSettings() => OpenSettings(SettingsPane.General);

    internal void OpenSettings(SettingsPane pane)
    {
        if (settings is null)
        {
            settings = new SettingsWindow(store, this, updater) { Owner = this };
            settings.Closed += (_, _) =>
            {
                settings = null;
                // Depois de um aviso aberto nos ajustes, o Windows entregaria o foco a outro app.
                Activate();
            };
            settings.Show();
        }
        settings.Open(pane);
        settings.Activate();
    }

    internal void BringToFront()
    {
        if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
        Activate();
    }

    /// Links clicados em outros programas, ou nada: aí só vem para a frente.
    internal void OpenFromOutside(List<string> links)
    {
        if (links.Count > 0 && prefs.LinksInLittleWindow)
        {
            foreach (var link in links) store.OpenLittle(link);
            return;
        }
        commandBar?.Close();
        foreach (var link in links) store.NewTab(link);
        BringToFront();
    }

    // MARK: Várias janelas

    IEnumerable<MainWindow> Others => Application.Current.Windows.OfType<MainWindow>().Where(w => w != this && !w.canClose);

    /// Soltar a aba arrastada onde o mouse está abre outra janela? Sim, fora do Brisa. Maximizado, ele
    /// não deixa nada de fora ao alcance: vale também sobre a página.
    bool IsDragAway()
    {
        var under = Native.OwnWindowUnderCursor;
        if (under == IntPtr.Zero) return true;
        return WindowState == WindowState.Maximized && under == new WindowInteropHelper(this).Handle
            && new Rect(Pages.RenderSize).Contains(Native.CursorIn(Pages));
    }

    /// Leva a aba, com a página como está, para uma janela nova embaixo do mouse.
    void OpenApart(Tab tab)
    {
        if (store.SpaceOf(tab) is null) return; // Fechou durante o arrasto.
        var place = Native.PlaceAtCursor(this, RestoreBounds.Size);
        // Sozinha, a aba já tem uma janela só dela: é a janela que vai para lá.
        var isAlone = store.IsAlone(tab);
        if (isAlone && WindowState != WindowState.Normal) return;
        var window = isAlone ? this : new MainWindow(prefs, this) { WindowStartupLocation = WindowStartupLocation.Manual };
        (window.Left, window.Top) = (place.Left, place.Top);
        if (isAlone) return;
        (window.Width, window.Height) = (place.Width, place.Height);
        window.Show();
        window.store.StartWith(tab);
        window.Activate();
    }

    /// Fecha esta janela sem perguntas. As outras continuam abertas; sem outra, o Brisa fecha.
    async void CloseNow()
    {
        if (canClose) return;
        canClose = true;
        if (Others.FirstOrDefault() is { } other)
        {
            // O Brisa acaba quando a janela marcada como principal fecha.
            if (Application.Current.MainWindow == this) Application.Current.MainWindow = other;
            store.Leave();
        }
        else await HideAndForget(store);
        Close();
    }

    // MARK: Eventos da janela

    void OnNewTab(object sender, RoutedEventArgs e) => OpenCommand(CommandMode.NewTab);

    /// Deslizar na horizontal (dois dedos no touchpad) sobre a barra lateral troca de perfil.
    IntPtr OnWindowMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int horizontalWheel = 0x020E;
        if (message != horizontalWheel || !sidebar.IsMouseOver || SideSlot.Content != sidebar) return IntPtr.Zero;
        handled = true;
        // Um gesto troca um perfil só: o próximo começa depois de uma pausa.
        var now = DateTime.UtcNow;
        if (now - lastSwipe > TimeSpan.FromMilliseconds(300)) swipe = 0;
        lastSwipe = now;
        if (double.IsNaN(swipe)) return IntPtr.Zero;
        swipe += (short)(wParam.ToInt64() >> 16);
        if (Math.Abs(swipe) < 120) return IntPtr.Zero;
        store.CycleSpace(swipe > 0 ? 1 : -1);
        swipe = double.NaN;
        return IntPtr.Zero;
    }

    /// O controle da WebView2 manda fechar a janela inteira quando uma página chama window.close(),
    /// e pode fazer isso antes de o WebDelegate saber. A janela espera esse aviso para decidir.
    void OnClosing(object? sender, CancelEventArgs e)
    {
        store.Save();
        SaveBounds();
        if (canClose) return;
        e.Cancel = true;
        if (store.IsPageClosing) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (store.IsPageClosing || canClose) return;
            if (Others.Any() || CanQuit()) CloseNow();
        });
    }

    bool CanQuit() => !store.Downloads.HasRunning
        || Dialogs.Confirm("Há downloads em andamento", "Se você sair agora, eles serão cancelados.", "Sair");

    /// "Sair do Brisa": fecha todas as janelas, e as abas de todas ficam para a próxima vez.
    internal void QuitIfSure()
    {
        if (CanQuit()) Quit();
    }

    /// Fecha sem perguntas: a pessoa já aceitou instalar a versão nova.
    static async void Quit()
    {
        var windows = Application.Current.Windows.OfType<MainWindow>().ToList();
        foreach (var window in windows)
        {
            window.canClose = true;
            window.SaveBounds();
        }
        if (windows.FirstOrDefault() is { } any) await HideAndForget(any.store);
        Application.Current.Shutdown();
    }

    /// As janelas somem na hora, e o motor apaga as anotações dele antes de fechar.
    static async Task HideAndForget(BrowserStore store)
    {
        store.SaveAll();
        foreach (var window in Application.Current.Windows.OfType<Window>().ToList()) window.Hide();
        await store.ForgetVisits();
    }

    /// Só a principal guarda o lugar dela.
    void SaveBounds()
    {
        if (!store.IsMain || fullScreen.IsOn || RestoreBounds is not { IsEmpty: false } bounds) return;
        prefs.IsMaximized = WindowState == WindowState.Maximized;
        prefs.WindowBounds = [bounds.Left, bounds.Top, bounds.Width, bounds.Height];
        prefs.Save();
    }

    protected override void OnClosed(EventArgs e)
    {
        // O Brisa pode continuar aberto em outra janela: nada do que é de todas deve segurar esta.
        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnWindowsPreferenceChanged;
        Application.Current.Deactivated -= OnAppDeactivated;
        Application.Current.SessionEnding -= OnSessionEnding;
        prefs.PropertyChanged -= OnPreferenceChanged;
        store.Extensions.Changed -= ShowSelection;
        sidebar.Detach();
        topTabs.Detach();
        peekTimer.Stop();
        controlTimer.Stop();
        store.SaveAll();
        base.OnClosed(e);
    }
}

/// Onde as páginas nascem: uma janela que nunca aparece nem fecha. O motor prende cada página à janela em
/// que ela nasceu; assim, ela pode passar de uma janela do Brisa para outra e continuar viva.
static class Nursery
{
    static readonly Grid pages = new();
    static readonly HwndSource window = Open();

    static HwndSource Open()
    {
        const int popup = unchecked((int)0x80000000);
        var source = new HwndSource(new HwndSourceParameters("Brisa") { WindowStyle = popup, Width = 1280, Height = 800 }) { RootVisual = pages };
        source.AddHook(IgnoreClose);
        return source;
    }

    /// Uma página que chama window.close() pode mandar fechar a janela em que nasceu, com todas as outras dentro.
    static IntPtr IgnoreClose(IntPtr handle, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int close = 0x0010;
        handled |= message == close;
        return IntPtr.Zero;
    }

    public static void Add(WebView2 view) => pages.Children.Add(view);

    public static void Remove(WebView2 view) => pages.Children.Remove(view);
}
