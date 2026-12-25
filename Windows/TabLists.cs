using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace Brisa;

/// Uma linha da barra lateral. Só é construída quando aparece: perfis importados podem ter centenas de abas.
record ListItem(Func<UIElement> Build);

class ListItemHost : Border
{
    public ListItemHost() => DataContextChanged += (_, _) =>
    {
        if (DataContext is ListItem item) Child = item.Build();
    };
}

/// Abas de um perfil, os downloads e a troca de perfil.
class SidebarView : UserControl
{
    public const double SidebarWidth = 244;

    readonly BrowserStore store;
    readonly MainWindow window;
    readonly ProfileButton profile;
    readonly ItemsControl list = new();
    readonly StackPanel downloads = new() { Margin = new(0, 0, 0, 6) };
    readonly WrapPanel dots = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new(8, 8, 8, 10) };
    /// O que a lista mostra agora, para só refazê-la quando muda.
    List<object> shown = [];
    Space? shownSpace;
    /// Linha entre as fixadas e as outras, depois de aparecer; null se não há fixadas.
    Border? pinnedEnd;
    bool hasPinned;

    public SidebarView(BrowserStore store, MainWindow window)
    {
        this.store = store;
        this.window = window;
        Width = SidebarWidth;
        Focusable = false;
        Background = Brushes.Transparent;

        profile = new ProfileButton(store, window, showsName: true) { HorizontalAlignment = HorizontalAlignment.Left };
        var more = window.MenuButton();
        DockPanel.SetDock(more, Dock.Right);
        var top = new DockPanel { Margin = new(10, 8, 10, 8), Children = { more, profile } };

        list.ItemTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(ListItemHost)) };
        list.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)));
        list.Focusable = false;
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetScrollUnit(list, ScrollUnit.Pixel);
        // O modelo do ItemsControl não rola; com um ScrollViewer por fora, a virtualização não funcionaria.
        var template = new ControlTemplate(typeof(ItemsControl));
        var frame = new FrameworkElementFactory(typeof(ScrollViewer));
        frame.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
        frame.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        frame.SetValue(ScrollViewer.CanContentScrollProperty, true);
        frame.SetValue(FocusableProperty, false);
        frame.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
        template.VisualTree = frame;
        list.Template = template;

        var middle = new Border { Child = list, Background = Brushes.Transparent, ClipToBounds = true };
        TabView.AcceptOutside(middle, store, IsPinnedArea);
        var pinZone = new PinZone(store, "Solte aqui para fixar", IsPinnedHidden) { Margin = new(10, 0, 10, 6) };

        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(pinZone, Dock.Top);
        DockPanel.SetDock(dots, Dock.Bottom);
        DockPanel.SetDock(downloads, Dock.Bottom);
        Content = new DockPanel { Children = { top, pinZone, dots, downloads, middle } };
        store.Downloads.Changed += RefreshDownloads;
        RefreshDownloads();
    }

    /// A janela fechou: a lista de downloads, que é de todas, não precisa mais avisar esta.
    public void Detach() => store.Downloads.Changed -= RefreshDownloads;

    /// As fixadas vão do começo da lista até a linha.
    bool IsPinnedArea(DragEventArgs e)
    {
        if (!hasPinned) return false;
        // Em uma lista longa, a linha pode estar fora da tela: a aba continua na seção dela.
        if (pinnedEnd is not { IsVisible: true }) return TabView.Dragged?.IsPinned == true;
        return e.GetPosition(pinnedEnd).Y <= pinnedEnd.ActualHeight;
    }

    /// Não há fixadas, ou a lista rolou para baixo delas.
    bool IsPinnedHidden() => !hasPinned
        || (VisualTreeHelper.GetChildrenCount(list) > 0 && VisualTreeHelper.GetChild(list, 0) is ScrollViewer { VerticalOffset: > 0 });

    public void Refresh()
    {
        profile.Refresh();
        RefreshDots();

        var space = store.CurrentSpace;
        var pinned = store.VisibleTabs.Where(t => t.IsPinned).ToList();
        var others = store.VisibleTabs.Where(t => !t.IsPinned).ToList();
        var usesGrid = store.Prefs.PinnedGrid;
        List<object> next = [space, space.Color, usesGrid, .. Keys(space, pinned), "|", .. Keys(space, others)];
        if (next.SequenceEqual(shown)) return;
        shown = next;
        hasPinned = pinned.Count > 0;
        pinnedEnd = null;

        var items = new List<ListItem>();
        if (hasPinned)
        {
            if (usesGrid) items.Add(new(() => PinnedGrid(pinned)));
            else items.AddRange(space.Rows(pinned).Select(row => new ListItem(() => TabRows.Build(store, row, isHorizontal: false))));
            items.Add(new(() => pinnedEnd = Divider()));
        }
        items.Add(new(NewTabButton));
        items.AddRange(space.Rows(others).Select(row => new ListItem(() => TabRows.Build(store, row, isHorizontal: false))));
        list.ItemsSource = items;

        if (shownSpace != null && shownSpace != space)
        {
            var spaces = store.Spaces.ToList();
            Ui.Appear(list, store.Prefs, fromX: spaces.IndexOf(space) >= spaces.IndexOf(shownSpace) ? 40 : -40);
        }
        shownSpace = space;
    }

    /// Muda quando uma aba entra, sai, troca de lugar ou passa a dividir a tela.
    static IEnumerable<object> Keys(Space space, List<Tab> tabs) =>
        tabs.SelectMany(t => new object[] { t, (object?)space.PairOf(t) ?? "" });

    UIElement PinnedGrid(List<Tab> tabs)
    {
        var grid = new UniformGrid { Columns = 4, Margin = new(7, 0, 7, 0) };
        foreach (var tab in tabs)
            grid.Children.Add(new TabView(store, tab, isTile: true, isHorizontal: true, height: 44, showsSplit: store.PartnerOf(tab) != null)
            {
                Margin = new(3),
            });
        return grid;
    }

    static Border Divider()
    {
        var line = new Border { Height = 1, Margin = new(10, 6, 10, 6) };
        line.SetResourceReference(Border.BackgroundProperty, "DividerStrokeColorDefaultBrush");
        return line;
    }

    UIElement NewTabButton()
    {
        var button = new Button
        {
            Height = 32,
            Margin = new(10, 0, 10, 3),
            Padding = new(9, 0, 9, 0),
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
        downloads.Children.Add(Divider());
        foreach (var item in store.Downloads.Items.Take(4)) downloads.Children.Add(new DownloadRow(item, store.Downloads));
    }
}

/// Abas na horizontal, no topo da janela.
class TopTabBar : UserControl
{
    readonly BrowserStore store;
    readonly ProfileButton profile;
    readonly StackPanel list = new() { Orientation = Orientation.Horizontal };
    readonly ScrollViewer scroller;
    readonly Button downloads;
    List<object> shown = [];
    Tab? shownTab;

    public TopTabBar(BrowserStore store, MainWindow window)
    {
        this.store = store;
        Height = 44;
        Focusable = false;
        Background = Brushes.Transparent;

        profile = new ProfileButton(store, window, showsName: false) { VerticalAlignment = VerticalAlignment.Center };
        var more = window.MenuButton();
        var add = Ui.IconButton("\uE710", "Nova aba (Ctrl+T)", () => window.OpenCommand(CommandMode.NewTab));
        downloads = Ui.IconButton("\uE896", "Downloads", OpenDownloads);
        foreach (var button in new[] { more, downloads, add }) DockPanel.SetDock(button, Dock.Right);

        scroller = new ScrollViewer
        {
            Content = list,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            Margin = new(8, 0, 4, 0),
            Background = Brushes.Transparent,
        };
        scroller.PreviewMouseWheel += (_, e) =>
        {
            scroller.ScrollToHorizontalOffset(scroller.HorizontalOffset - e.Delta);
            e.Handled = true;
        };
        TabView.AcceptOutside(scroller, store, IsPinnedArea);
        var pinZone = new PinZone(store, "Fixar", IsPinnedHidden) { Margin = new(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };

        Content = new DockPanel { Margin = new(10, 0, 10, 0), Children = { profile, pinZone, more, downloads, add, scroller } };
        store.Downloads.Changed += RefreshDownloads;
        RefreshDownloads();
    }

    /// A janela fechou: a lista de downloads, que é de todas, não precisa mais avisar esta.
    public void Detach() => store.Downloads.Changed -= RefreshDownloads;

    FrameworkElement? LastPinned => list.Children.OfType<FrameworkElement>().LastOrDefault(v => ((Tab[])v.Tag)[0].IsPinned);

    /// As fixadas vão do começo da fileira até o fim da última delas.
    bool IsPinnedArea(DragEventArgs e) => LastPinned is { } last && e.GetPosition(last).X <= last.ActualWidth;

    /// Não há fixadas, ou a fileira rolou para além delas.
    bool IsPinnedHidden() => LastPinned is null || scroller.HorizontalOffset > 0;

    public void Refresh()
    {
        profile.Refresh();
        var space = store.CurrentSpace;
        var tabs = store.VisibleTabs;
        List<object> next = [space, space.Color, .. tabs.SelectMany(t => new object[] { t, t.IsPinned, (object?)space.PairOf(t) ?? "" })];
        if (!next.SequenceEqual(shown))
        {
            shown = next;
            list.Children.Clear();
            foreach (var row in space.Rows(tabs))
            {
                var view = (FrameworkElement)TabRows.Build(store, row, isHorizontal: true);
                view.Tag = row;
                list.Children.Add(view);
            }
        }
        if (store.SelectedTab == shownTab) return;
        shownTab = store.SelectedTab;
        if (shownTab is null) return;
        // A aba escolhida pode estar fora da parte visível da fileira.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
            list.Children.OfType<FrameworkElement>().FirstOrDefault(v => ((Tab[])v.Tag).Contains(shownTab))?.BringIntoView());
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
        TabView.AcceptOutside(this, store, _ => true);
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
    public static UIElement Build(BrowserStore store, Tab[] row, bool isHorizontal)
    {
        var margin = isHorizontal ? new Thickness(0, 0, 4, 0) : new Thickness(10, 0, 10, 3);
        if (row is [var tab])
        {
            var isTile = isHorizontal && tab.IsPinned;
            // O par está em outra seção (uma das abas é fixada): o ícone mostra a divisão.
            return new TabView(store, tab, isTile, isHorizontal, 32, store.PartnerOf(tab) != null)
            {
                Margin = margin,
                Width = isTile ? 36 : isHorizontal ? 180 : double.NaN,
            };
        }

        var color = store.SpaceOf(row[0])?.Tint ?? Colors.Gray;
        var line = new Border { Width = 1, Height = 16 };
        line.SetResourceReference(Border.BackgroundProperty, "DividerStrokeColorDefaultBrush");
        var pair = new Grid
        {
            ColumnDefinitions = { new(), new() { Width = GridLength.Auto }, new() },
            Children =
            {
                new TabView(store, row[0], false, isHorizontal, 32, false), line,
                new TabView(store, row[1], false, isHorizontal, 32, false),
            },
        };
        Grid.SetColumn(line, 1);
        Grid.SetColumn(pair.Children[2], 2);
        var frame = new Border
        {
            Margin = margin,
            Padding = new(2),
            CornerRadius = new(10),
            BorderThickness = new(1),
            Background = new SolidColorBrush(Ui.Alpha(color, 0.12)),
            BorderBrush = new SolidColorBrush(Ui.Alpha(color, 0.6)),
            Width = isHorizontal ? 280 : double.NaN,
            Child = pair,
        };
        System.Windows.Automation.AutomationProperties.SetName(frame, "Tela dividida");
        return frame;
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
