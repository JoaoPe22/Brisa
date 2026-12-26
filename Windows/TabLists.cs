using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace Brisa;

/// Abas de um perfil, os downloads e a troca de perfil.
class SidebarView : UserControl
{
    readonly BrowserStore store;
    readonly MainWindow window;
    readonly ProfileButton profile;
    readonly TabBoard board;
    readonly StackPanel downloads = new() { Margin = new(0, 0, 0, 6) };
    readonly WrapPanel dots = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new(8, 8, 8, 10) };
    Space? shownSpace;
    DateTime lastPreview;

    public SidebarView(BrowserStore store, MainWindow window)
    {
        this.store = store;
        this.window = window;
        Focusable = false;
        Background = Brushes.Transparent;

        profile = new ProfileButton(store, window, showsName: true) { HorizontalAlignment = HorizontalAlignment.Left };
        var more = window.MenuButton();
        DockPanel.SetDock(more, Dock.Right);
        var top = new DockPanel { Margin = new(10, 6, 10, 6), Children = { more, profile } };

        board = new TabBoard(store, isTop: false, NewTabButton);
        var pinZone = new PinZone(store, "Solte aqui para fixar", () => board.IsPinnedHidden) { Margin = new(10, 0, 10, 6) };

        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(pinZone, Dock.Top);
        DockPanel.SetDock(dots, Dock.Bottom);
        DockPanel.SetDock(downloads, Dock.Bottom);
        Content = new DockPanel { Children = { top, pinZone, dots, downloads, board.Host } };
        store.Downloads.Changed += RefreshDownloads;
        RefreshDownloads();
    }

    /// A janela fechou: a lista de downloads, que é de todas, não precisa mais avisar esta.
    public void Detach() => store.Downloads.Changed -= RefreshDownloads;

    /// O mouse chegou perto das abas: atualiza a imagem da página que está na tela, para a prévia não mostrar uma antiga.
    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        if (store.SelectedTab is not { } tab || DateTime.UtcNow - lastPreview < TimeSpan.FromSeconds(3)) return;
        lastPreview = DateTime.UtcNow;
        store.RefreshPreview(tab);
    }

    public void Refresh()
    {
        profile.Refresh();
        RefreshDots();
        board.Refresh();

        var space = store.CurrentSpace;
        if (shownSpace != null && shownSpace != space)
        {
            var spaces = store.Spaces.ToList();
            Ui.Appear(board.Host, store.Prefs, fromX: spaces.IndexOf(space) >= spaces.IndexOf(shownSpace) ? 40 : -40);
        }
        shownSpace = space;
    }

    FrameworkElement NewTabButton()
    {
        var button = new Button
        {
            Padding = new(9, 0, 9, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            ToolTip = "Ctrl+T",
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { new Border { Width = 16, Child = Ui.Icon("\uE710", 11) }, new TextBlock { Text = "Nova aba", FontSize = 12, Margin = new(8, 0, 0, 0) } },
            },
        };
        button.SetResourceReference(StyleProperty, "PlainButton");
        button.Click += (_, _) => window.OpenCommand(CommandMode.NewTab);
        return button;
    }

    /// Troca rápida de perfil. Deslizar na horizontal sobre a barra faz o mesmo.
    void RefreshDots()
    {
        dots.Children.Clear();
        dots.Visibility = store.Spaces.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (store.Spaces.Count < 2) return;
        foreach (var space in store.Spaces)
        {
            var button = new Button
            {
                Content = Ui.Badge(space, space == store.CurrentSpace ? 22 : 19),
                Opacity = space == store.CurrentSpace ? 1 : 0.45,
                Width = 28,
                Height = 28,
                Padding = new(0),
                ToolTip = space.Name,
            };
            button.SetResourceReference(StyleProperty, "PlainButton");
            System.Windows.Automation.AutomationProperties.SetName(button, space.Name);
            button.Click += (_, _) => store.SelectSpace(space);
            dots.Children.Add(button);
        }
    }

    void RefreshDownloads()
    {
        downloads.Children.Clear();
        if (store.Downloads.Items.Count == 0) return;
        var line = TabRows.Divider();
        line.Margin = new(10, 6, 10, 6);
        downloads.Children.Add(line);
        foreach (var item in store.Downloads.Items.Take(4)) downloads.Children.Add(new DownloadRow(item, store.Downloads));
    }
}

/// Abas na horizontal, no topo da janela.
class TopTabBar : UserControl
{
    readonly BrowserStore store;
    readonly ProfileButton profile;
    public const double BarHeight = 44;

    readonly TabBoard board;
    readonly Button downloads;
    readonly DockPanel row;
    Tab? shownTab;

    public TopTabBar(BrowserStore store, MainWindow window)
    {
        this.store = store;
        Height = BarHeight;
        Focusable = false;
        Background = Brushes.Transparent;

        profile = new ProfileButton(store, window, showsName: false) { VerticalAlignment = VerticalAlignment.Center };
        var more = window.MenuButton();
        var add = Ui.IconButton("\uE710", "Nova aba (Ctrl+T)", () => window.OpenCommand(CommandMode.NewTab));
        downloads = Ui.IconButton("\uE896", "Downloads", OpenDownloads);
        foreach (var button in new[] { more, downloads, add }) DockPanel.SetDock(button, Dock.Right);

        board = new TabBoard(store, isTop: true);
        board.Host.Margin = new(8, 0, 4, 0);
        var pinZone = new PinZone(store, "Fixar", () => board.IsPinnedHidden) { Margin = new(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };

        Content = row = new DockPanel { Margin = new(10, 0, 10, 0), Children = { profile, pinZone, more, downloads, add, board.Host } };
        store.Downloads.Changed += RefreshDownloads;
        RefreshDownloads();
    }

    /// A janela fechou: a lista de downloads, que é de todas, não precisa mais avisar esta.
    public void Detach() => store.Downloads.Changed -= RefreshDownloads;

    /// Espaço no fim da fileira para os botões da janela.
    public double EndRoom { set => row.Margin = new(10, 0, Math.Max(10, value), 0); }

    public void Refresh()
    {
        profile.Refresh();
        board.Refresh();
        if (store.SelectedTab == shownTab) return;
        shownTab = store.SelectedTab;
        if (shownTab is not { } tab) return;
        // A aba escolhida pode estar fora da parte visível da fileira.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => board.Reveal(tab));
    }

    void RefreshDownloads()
    {
        downloads.Visibility = store.Downloads.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        downloads.Content = store.Downloads.HasRunning ? "\uEBD3" : "\uE896";
    }

    void OpenDownloads()
    {
        var rows = new StackPanel { Width = 300, Margin = new(0, 8, 0, 8) };
        foreach (var item in store.Downloads.Items.Take(8)) rows.Children.Add(new DownloadRow(item, store.Downloads));
        var back = new Border { CornerRadius = new(8), BorderThickness = new(1), Child = rows };
        back.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        back.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        var popup = new Popup { PlacementTarget = downloads, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, Child = back };
        void Close() => popup.IsOpen = false;
        store.Downloads.Changed += Close;
        popup.Closed += (_, _) => store.Downloads.Changed -= Close;
        popup.IsOpen = true;
    }
}

/// Lugar para fixar a aba arrastada quando as fixadas não estão à vista. Só aparece durante o arrasto.
class PinZone : Border
{
    readonly BrowserStore store;
    readonly Func<bool> isNeeded;

    public PinZone(BrowserStore store, string text, Func<bool> isNeeded)
    {
        this.store = store;
        this.isNeeded = isNeeded;
        Height = 32;
        Padding = new(10, 0, 10, 0);
        CornerRadius = new(8);
        BorderThickness = new(1);
        Visibility = Visibility.Collapsed;
        SetResourceReference(BorderBrushProperty, "AccentFillColorDefaultBrush");
        Highlight(false);
        Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { Ui.Icon("\uE718", 12), new TextBlock { Text = text, FontSize = 12, Margin = new(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center } },
        };
        AllowDrop = true;
        DragOver += (_, e) =>
        {
            e.Effects = TabView.Dragged is { } moved && store.CanTake(moved) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        Drop += (_, e) =>
        {
            e.Handled = true;
            if (TabView.Dragged is not { } moved) return;
            // A lista é refeita: espera o arrasto terminar para não apagar quem o começou.
            Dispatcher.BeginInvoke(() => store.DropInSection(moved, isPinned: true));
        };
        DragEnter += (_, _) => Highlight(true);
        DragLeave += (_, _) => Highlight(false);
        // Ouve os arrastos só enquanto está em uma janela, para não a segurar depois de fechada.
        Loaded += (_, _) =>
        {
            TabView.DragChanged -= Update;
            TabView.DragChanged += Update;
        };
        Unloaded += (_, _) => TabView.DragChanged -= Update;
    }

    void Highlight(bool isOn) =>
        SetResourceReference(BackgroundProperty, isOn ? "SubtleFillColorSecondaryBrush" : "SubtleFillColorTertiaryBrush");

    void Update()
    {
        Highlight(false);
        Visibility = TabView.Dragged is { IsPinned: false } tab && store.CanTake(tab) && isNeeded() ? Visibility.Visible : Visibility.Collapsed;
    }
}

static class TabRows
{
    /// Linha da lista: uma aba, ou as duas de uma tela dividida lado a lado.
    public static FrameworkElement Build(BrowserStore store, Tab[] row, bool isTile, bool isTop, bool showsSplit)
    {
        // O par está em outra seção (uma das abas é fixada): o ícone mostra a divisão.
        if (row is [var tab]) return new TabView(store, tab, isTile, isTop, showsSplit);

        var color = store.SpaceOf(row[0])?.Tint ?? Colors.Gray;
        var line = new Border { Width = 1, Height = 16 };
        line.SetResourceReference(Border.BackgroundProperty, "DividerStrokeColorDefaultBrush");
        var pair = new Grid
        {
            ColumnDefinitions = { new(), new() { Width = GridLength.Auto }, new() },
            Children =
            {
                new TabView(store, row[0], false, isTop, false), line,
                new TabView(store, row[1], false, isTop, false),
            },
        };
        Grid.SetColumn(line, 1);
        Grid.SetColumn(pair.Children[2], 2);
        var frame = new Border
        {
            Padding = new(2),
            CornerRadius = new(10),
            BorderThickness = new(1),
            Background = new SolidColorBrush(Ui.Alpha(color, 0.12)),
            BorderBrush = new SolidColorBrush(Ui.Alpha(color, 0.6)),
            Child = pair,
        };
        System.Windows.Automation.AutomationProperties.SetName(frame, "Tela dividida");
        return frame;
    }

    /// As abas desenhadas em uma linha que saiu de `Build`.
    public static IEnumerable<TabView> TabsIn(FrameworkElement view) => view switch
    {
        TabView single => [single],
        Border { Child: Grid pair } => pair.Children.OfType<TabView>(),
        _ => [],
    };

    public static Border Divider()
    {
        var line = new Border { Height = 1 };
        line.SetResourceReference(Border.BackgroundProperty, "DividerStrokeColorDefaultBrush");
        return line;
    }
}

class DownloadRow : UserControl
{
    public DownloadRow(DownloadItem item, DownloadManager manager)
    {
        DataContext = item;
        Focusable = false;
        Background = Brushes.Transparent;
        Padding = new(16, 4, 12, 4);
        SetBinding(ToolTipProperty, new Binding(nameof(DownloadItem.Help)) { Mode = BindingMode.OneWay });

        var remove = Ui.IconButton("\uE711", item.IsRunning ? "Cancelar download" : "Tirar da lista", () => manager.Remove(item));
        remove.Width = remove.Height = 20;
        remove.FontSize = 9;
        DockPanel.SetDock(remove, Dock.Right);

        var text = new StackPanel { Margin = new(8, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = item.Name, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis });
        if (item.IsRunning)
        {
            var bar = new ProgressBar { Maximum = 1, Margin = new(0, 3, 0, 0), IsIndeterminate = !item.HasSize };
            bar.SetBinding(RangeBase.ValueProperty, new Binding(nameof(DownloadItem.Progress)) { Mode = BindingMode.OneWay });
            text.Children.Add(bar);
        }
        Content = new DockPanel { Children = { remove, Ui.Icon(item.Symbol, 13), text } };
        MouseLeftButtonUp += (_, _) => DownloadManager.Reveal(item);
    }
}

/// Botão com o perfil atual; abre a lista de perfis.
class ProfileButton : Button
{
    readonly BrowserStore store;
    readonly MainWindow window;
    readonly bool showsName;

    public ProfileButton(BrowserStore store, MainWindow window, bool showsName)
    {
        this.store = store;
        this.window = window;
        this.showsName = showsName;
        Height = 30;
        MaxWidth = 185;
        Padding = new(4, 0, 8, 0);
        SetResourceReference(StyleProperty, "PlainButton");
    }

    public void Refresh()
    {
        var space = store.CurrentSpace;
        System.Windows.Automation.AutomationProperties.SetName(this, $"Perfil: {space.Name}");
        ToolTip = showsName ? null : space.Name;
        var arrow = Ui.Icon("\uE70D", 9);
        arrow.Margin = new(8, 0, 0, 0);
        DockPanel.SetDock(arrow, Dock.Right);
        var row = new DockPanel { Children = { Ui.Badge(space, 22), arrow } };
        if (showsName)
            row.Children.Add(new TextBlock
            {
                Text = space.Name,
                FontWeight = FontWeights.SemiBold,
                Margin = new(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        Content = row;
    }

    protected override void OnClick()
    {
        base.OnClick();
        var menu = new ContextMenu();
        foreach (var space in store.Spaces)
        {
            var item = Ui.Item(space.Name, () => store.SelectSpace(space), Detail(space), icon: Ui.Badge(space, 18));
            if (space == store.CurrentSpace) item.FontWeight = FontWeights.SemiBold;
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Ui.Item("Novo perfil…", window.Commands.AddSpace, icon: Ui.Icon("\uE710")));
        menu.Items.Add(Ui.Item("Navegação anônima", window.Commands.OpenPrivate, "Ctrl+Shift+N", icon: Ui.Icon(Space.PrivateSymbol)));
        if (store.Spaces.Any(s => s.IsPrivate))
            menu.Items.Add(Ui.Item("Encerrar navegação anônima", store.ClosePrivateSpace, icon: Ui.Icon("\uE711")));
        menu.Items.Add(Ui.Item("Gerenciar perfis…", () => window.OpenSettings(SettingsPane.Profiles), icon: Ui.Icon("\uE713")));
        Ui.Open(menu, this);
    }

    static string Detail(Space space)
    {
        var tabs = space.Tabs.Count == 1 ? "1 aba" : $"{space.Tabs.Count} abas";
        if (space.IsPrivate) return $"{tabs}, sem histórico";
        return space.HasOwnLogins ? $"{tabs}, logins próprios" : $"{tabs}, logins compartilhados";
    }
}
