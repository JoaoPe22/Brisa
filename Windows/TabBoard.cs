using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Brisa;

/// Onde as abas ficam, na lateral ou no topo. Calcula o lugar de cada uma e a leva até lá deslizando: vale ao mudar
/// a largura, abrir, fechar e arrastar. Só as abas à vista existem de verdade: perfis importados podem ter centenas.
class TabBoard : Panel
{
    /// Medidas das abas, com o espaço até a próxima.
    const double TabHeight = 32, PairHeight = 38, TileHeight = 44, Spacing = 3, Side = 10;
    const double SmallestCell = 56, CellMargin = 3, CellHeight = TileHeight + 2 * CellMargin, GridSide = Side - CellMargin;
    const double TopTile = 36, TopTab = 180, TopPair = 280, TopSpacing = 4;

    /// O que define o desenho de um lugar: enquanto não muda, a mesma aba na tela é reaproveitada.
    record struct Look(string Part, Tab? First, Tab? Second, bool IsPinned, bool IsTile, bool IsSplit, string Color);

    /// `Name` é a aba (ou a parte) que está ali; `Column`, a posição na linha.
    record Slot(Look Look, object Name, Tab[] Tabs, Rect Place, double Column);

    /// Onde a aba arrastada vai cair: a seção e a posição entre as outras.
    record struct Spot(bool IsPinned, int Index);

    readonly BrowserStore store;
    readonly bool isTop;
    readonly Func<FrameworkElement>? newTab;
    readonly Dictionary<Look, FrameworkElement> views = [];
    Space? space;
    List<Tab[]> pinned = [], others = [];
    List<Slot> slots = [];
    /// O lugar de cada aba na última vez: é de lá que ela sai deslizando.
    Dictionary<object, Slot> before = [];
    Spot? spot;
    Tab? splitWith;
    (Tab Tab, Point Point)? landing;
    /// A primeira vez e a troca de perfil aparecem prontas.
    bool jumps = true;

    readonly ScrollViewer scroller;

    /// A lista com a rolagem, que também recebe as abas arrastadas.
    public Border Host { get; }

    public TabBoard(BrowserStore store, bool isTop, Func<FrameworkElement>? newTab = null)
    {
        this.store = store;
        this.isTop = isTop;
        this.newTab = newTab;
        Focusable = false;
        scroller = new ScrollViewer
        {
            Content = this,
            Focusable = false,
            VerticalScrollBarVisibility = isTop ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = isTop ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled,
        };
        scroller.ScrollChanged += (_, _) => InvalidateMeasure();
        if (isTop)
            scroller.PreviewMouseWheel += (_, e) =>
            {
                scroller.ScrollToHorizontalOffset(scroller.HorizontalOffset - e.Delta);
                e.Handled = true;
            };
        Host = new Border { Child = scroller, Background = Brushes.Transparent, ClipToBounds = true, AllowDrop = true };
        Host.DragOver += OnOver;
        Host.DragLeave += OnLeave;
        Host.Drop += OnDropped;
        // Ouve os arrastos só enquanto está em uma janela, para não a segurar depois de fechada.
        Loaded += (_, _) =>
        {
            TabView.DragChanged -= OnDragChanged;
            TabView.DragChanged += OnDragChanged;
        };
        Unloaded += (_, _) => TabView.DragChanged -= OnDragChanged;
    }

    /// Não há fixadas, ou a lista rolou para além delas.
    public bool IsPinnedHidden => pinned.Count == 0 || scroller.VerticalOffset > 0 || scroller.HorizontalOffset > 0;

    public void Refresh()
    {
        jumps |= space != store.CurrentSpace;
        space = store.CurrentSpace;
        var tabs = store.VisibleTabs;
        pinned = space.Rows(tabs.FindAll(t => t.IsPinned));
        others = space.Rows(tabs.FindAll(t => !t.IsPinned));
        InvalidateMeasure();
    }

    /// Rola a fileira até a aba, se ela estiver fora da parte visível.
    public void Reveal(Tab tab)
    {
        if (!before.TryGetValue(tab, out var slot)) return;
        if (slot.Place.Left < scroller.HorizontalOffset) scroller.ScrollToHorizontalOffset(slot.Place.Left);
        else if (slot.Place.Right > scroller.HorizontalOffset + scroller.ViewportWidth)
            scroller.ScrollToHorizontalOffset(slot.Place.Right - scroller.ViewportWidth);
    }

    // MARK: Lugares

    static bool IsAlone(Tab[] row, Tab? tab) => row is [var only] && only == tab;

    /// As linhas de uma seção sem a aba arrastada; do par dela, sobra a outra.
    List<Tab[]> RowsWithout(Tab moved, bool isPinned) =>
        [.. (isPinned ? pinned : others).Select(r => r.Contains(moved) ? [.. r.Where(t => t != moved)] : r).Where(r => r.Length > 0)];

    /// As linhas de uma seção com a aba arrastada onde ela cairia. Sem um destino, ficam como são.
    List<Tab[]> Rows(bool isPinned, Spot? target)
    {
        if (target is not { } at || TabView.Dragged is not { } moved) return isPinned ? pinned : others;
        var rows = RowsWithout(moved, isPinned);
        if (at.IsPinned == isPinned) rows.Insert(Math.Min(at.Index, rows.Count), [moved]);
        return rows;
    }

    /// Uma fixada no ar deixa aberto o lugar das fixadas, para poder voltar mesmo sendo a única.
    bool KeepsPinned => TabView.Dragged is { IsPinned: true } moved && moved.Owner == store;

    static int Columns(double width) => Math.Max(1, (int)((width - 2 * GridSide) / SmallestCell));

    (List<Slot> Slots, Size Size) Plan(double width, Spot? target)
    {
        var (first, rest) = (Rows(true, target), Rows(false, target));
        var result = new List<Slot>();
        return (result, isTop ? PlanTop(result, first, rest) : PlanSide(result, first, rest, width));
    }

    Slot Place(Tab[] row, bool isPinned, bool isTile, Rect place, double column)
    {
        // Uma sozinha na linha pode ter o par em outra seção: o ícone mostra a divisão.
        var isSplit = row.Length == 1 && store.PartnerOf(row[0]) != null;
        var look = new Look("", row[0], row.ElementAtOrDefault(1), isPinned, isTile, isSplit, store.SpaceOf(row[0])?.Color ?? "");
        return new(look, row[0], row, place, column);
    }

    static Slot Part(string part, Rect place) => new(new(part, null, null, false, false, false, ""), part, [], place, 0);

    Size PlanSide(List<Slot> result, List<Tab[]> first, List<Tab[]> rest, double width)
    {
        double y = 0, full = Math.Max(0, width - 2 * Side);
        void AddRows(List<Tab[]> rows, bool isPinned)
        {
            foreach (var row in rows)
            {
                var height = row.Length == 2 ? PairHeight : TabHeight;
                result.Add(Place(row, isPinned, false, new(Side, y, full, height), 0));
                y += height + Spacing;
            }
        }

        if (first.Count > 0 || KeepsPinned)
        {
            if (store.Prefs.PinnedGrid)
            {
                var columns = Columns(width);
                var cell = Math.Max(0, width - 2 * GridSide) / columns;
                // Na grade, as duas de um par ficam cada uma no seu bloco.
                var tiles = first.SelectMany(r => r).ToList();
                for (var i = 0; i < tiles.Count; i++)
                {
                    var column = i % columns;
                    double left = Math.Round(column * cell), right = Math.Round((column + 1) * cell);
                    result.Add(Place([tiles[i]], true, true, new(GridSide + left + CellMargin, i / columns * CellHeight + CellMargin,
                        Math.Max(0, right - left - 2 * CellMargin), TileHeight), column + 1));
                }
                y = Math.Max(1, (tiles.Count + columns - 1) / columns) * CellHeight;
            }
            else
            {
                AddRows(first, true);
                y = Math.Max(y, TabHeight + Spacing);
            }
            result.Add(Part("line", new(Side, y + 6, full, 1)));
            y += 13;
        }
        if (newTab != null)
        {
            result.Add(Part("new", new(Side, y, full, TabHeight)));
            y += TabHeight + Spacing;
        }
        AddRows(rest, false);
        return new(width, y);
    }

    Size PlanTop(List<Slot> result, List<Tab[]> first, List<Tab[]> rest)
    {
        double x = 0;
        void AddRows(List<Tab[]> rows, bool isPinned)
        {
            foreach (var row in rows)
            {
                var isPair = row.Length == 2;
                var width = isPair ? TopPair : isPinned ? TopTile : TopTab;
                var height = isPair ? PairHeight : TabHeight;
                // Na fileira, toda mudança de lugar é para o lado: cada posição conta como uma coluna.
                result.Add(Place(row, isPinned, isPinned && !isPair, new(x, (TopTabBar.BarHeight - height) / 2, width, height), x));
                x += width + TopSpacing;
            }
        }
        AddRows(first, true);
        if (first.Count == 0 && KeepsPinned) x = TopTile + TopSpacing;
        AddRows(rest, false);
        return new(x, TopTabBar.BarHeight);
    }

    protected override Size MeasureOverride(Size available)
    {
        (slots, var size) = Plan(double.IsInfinity(available.Width) ? 0 : available.Width, spot);
        var visible = Visible;
        var wanted = new HashSet<Look>();
        foreach (var slot in slots)
        {
            if (!slot.Place.IntersectsWith(visible)) continue;
            // O vão da aba arrastada fica vazio: ela está com o mouse.
            var isGap = TabView.Dragged != null && IsAlone(slot.Tabs, TabView.Dragged);
            if (!views.TryGetValue(slot.Look, out var view))
            {
                if (isGap) continue;
                view = Build(slot);
                view.RenderTransform = new TranslateTransform();
                views[slot.Look] = view;
                Children.Add(view);
            }
            view.Opacity = isGap ? 0 : 1;
            wanted.Add(slot.Look);
            view.Measure(slot.Place.Size);
        }
        foreach (var (look, view) in views.Where(v => !wanted.Contains(v.Key)).ToList())
        {
            // Quem começou o arrasto, ou está com o mouse apertado, precisa continuar na janela até o fim.
            if (view.IsMouseCaptureWithin || (TabView.Source is { } source && (view == source || view.IsAncestorOf(source))))
            {
                view.Opacity = 0;
                continue;
            }
            Children.Remove(view);
            views.Remove(look);
        }
        return size;
    }

    /// A parte da lista à vista, com uma folga para rolar sem buracos.
    Rect Visible
    {
        get
        {
            const double margin = 300, unknown = 2000, all = 100_000;
            var viewport = isTop ? scroller.ViewportWidth : scroller.ViewportHeight;
            var length = (viewport > 0 ? viewport : unknown) + 2 * margin;
            return isTop ? new(scroller.HorizontalOffset - margin, -all, length, 2 * all) : new(-all, scroller.VerticalOffset - margin, 2 * all, length);
        }
    }

    FrameworkElement Build(Slot slot) => slot.Look.Part switch
    {
        "line" => TabRows.Divider(),
        "new" => newTab!(),
        _ => TabRows.Build(store, slot.Tabs, slot.Look.IsTile, isTop, slot.Look.IsSplit),
    };

    // MARK: Movimento

    protected override Size ArrangeOverride(Size final)
    {
        var moves = store.Prefs.Animates && !jumps && IsLoaded;
        var now = new Dictionary<object, Slot>();
        foreach (var slot in slots)
        {
            now[slot.Name] = slot;
            foreach (var tab in slot.Tabs) now[tab] = slot;
            if (!views.TryGetValue(slot.Look, out var view)) continue;
            view.Arrange(slot.Place);
            if (moves) Slide(view, slot);
        }
        before = now;
        jumps = false;
        if (TabView.Dragged is null) landing = null;
        return final;
    }

    void Slide(FrameworkElement view, Slot slot)
    {
        if (TabView.Dragged is null && landing is { } land && slot.Tabs.Contains(land.Tab))
        {
            // Solta, a aba vai de onde o mouse a deixou até o lugar dela.
            Move(view, land.Point.X - slot.Place.X, land.Point.Y - slot.Place.Y);
            return;
        }
        if (!before.TryGetValue(slot.Name, out var old))
        {
            view.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Time) { EasingFunction = Ease, FillBehavior = FillBehavior.Stop });
            return;
        }
        // Na mesma coluna, a aba só acompanha a borda que a pessoa puxa: deslizar a deixaria para trás do mouse.
        var x = old.Column == slot.Column ? 0 : old.Place.X - slot.Place.X;
        var y = old.Place.Y - slot.Place.Y;
        if (x == 0 && y == 0) return;
        // Se ela ainda estava a caminho, parte de onde está agora.
        var move = (TranslateTransform)view.RenderTransform;
        Move(view, move.X + x, move.Y + y);
    }

    static readonly Duration Time = new(TimeSpan.FromMilliseconds(220));
    static readonly IEasingFunction Ease = FrozenEase();

    static CubicEase FrozenEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    /// Desliza da distância dada até o lugar da aba. Nada é medido de novo no caminho: só o desenho anda.
    static void Move(FrameworkElement view, double x, double y)
    {
        var move = (TranslateTransform)view.RenderTransform;
        DoubleAnimation From(double distance) => new(distance, 0, Time) { EasingFunction = Ease, FillBehavior = FillBehavior.Stop };
        move.BeginAnimation(TranslateTransform.XProperty, From(x));
        move.BeginAnimation(TranslateTransform.YProperty, From(y));
    }

    // MARK: Arrastar

    void OnDragChanged()
    {
        ShowSplit(null);
        spot = null;
        InvalidateMeasure();
    }

    void ShowAt(Spot? next)
    {
        if (spot == next) return;
        spot = next;
        InvalidateMeasure();
    }

    void ShowSplit(Tab? next)
    {
        if (splitWith == next) return;
        splitWith = next;
        foreach (var view in views.Values.SelectMany(TabRows.TabsIn)) view.ShowsSplit = view.Tab == next;
    }

    /// As vizinhas abrem espaço para a aba enquanto ela passa. Com Shift, ela divide a tela com a que está embaixo do mouse.
    void OnOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (TabView.Dragged is not { } moved || !store.CanTake(moved)) return;
        e.Effects = DragDropEffects.Move;
        ScrollNear(e.GetPosition(scroller));
        var point = e.GetPosition(this);
        var target = e.KeyStates.HasFlag(DragDropKeyStates.ShiftKey) ? SplitAt(point, moved) : null;
        ShowSplit(target);
        ShowAt(target is null ? SpotAt(point, moved) : null);
    }

    /// Perto de uma das pontas, a lista rola: o lugar da aba pode estar fora da tela.
    void ScrollNear(Point point)
    {
        const double edge = 24, step = 12;
        var (mouse, length) = isTop ? (point.X, scroller.ViewportWidth) : (point.Y, scroller.ViewportHeight);
        var move = mouse < edge ? -step : mouse > length - edge ? step : 0;
        if (move == 0) return;
        if (isTop) scroller.ScrollToHorizontalOffset(scroller.HorizontalOffset + move);
        else scroller.ScrollToVerticalOffset(scroller.VerticalOffset + move);
    }

    void OnLeave(object sender, DragEventArgs e)
    {
        // Passar de uma aba para outra também avisa: só vale sair da lista.
        if (new Rect(Host.RenderSize).Contains(Native.CursorIn(Host))) return;
        ShowSplit(null);
        ShowAt(null);
    }

    void OnDropped(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (TabView.Dragged is not { } moved || !store.CanTake(moved)) return;
        var (target, at) = (splitWith, spot);
        landing = (moved, e.GetPosition(this) - TabView.Grab);
        // A lista é refeita: espera o arrasto terminar para não apagar quem o começou.
        Dispatcher.BeginInvoke(() =>
        {
            if (target != null) store.DropTab(moved, target, DropPlace.Split);
            else if (at is { } place) Land(moved, place);
        });
    }

    void Land(Tab moved, Spot at)
    {
        // Voltou para o lugar de onde saiu.
        if ((at.IsPinned ? pinned : others).FindIndex(r => IsAlone(r, moved)) == at.Index) return;
        var rows = RowsWithout(moved, at.IsPinned);
        if (rows.Count == 0)
        {
            store.DropInSection(moved, at.IsPinned);
            return;
        }
        // Um par fica no lugar da primeira das duas na lista do perfil.
        var order = store.VisibleTabs;
        if (at.Index < rows.Count) store.DropTab(moved, rows[at.Index].MinBy(order.IndexOf)!, DropPlace.Before);
        else store.DropTab(moved, rows[^1].MaxBy(order.IndexOf)!, DropPlace.After);
    }

    /// A aba embaixo do mouse, com as outras nos lugares normais: só divide com uma da mesma seção e janela.
    Tab? SplitAt(Point point, Tab moved)
    {
        if (moved.Owner != store) return null;
        var slot = Plan(ActualWidth, null).Slots.Find(s => s.Place.Contains(point));
        if (slot is null || slot.Tabs.Length == 0 || slot.Look.IsPinned != moved.IsPinned || slot.Tabs.Contains(moved)) return null;
        return slot.Tabs.Length == 2 && point.X > slot.Place.X + slot.Place.Width / 2 ? slot.Tabs[1] : slot.Tabs[0];
    }

    Spot? SpotAt(Point point, Tab moved)
    {
        var isPinned = IsPinnedAt(point);
        var rows = RowsWithout(moved, isPinned);
        int index;
        if (isPinned && !isTop && store.Prefs.PinnedGrid)
        {
            var columns = Columns(ActualWidth);
            var cell = Math.Max(1, (ActualWidth - 2 * GridSide) / columns);
            var column = Math.Clamp((int)((point.X - GridSide) / cell), 0, columns - 1);
            var tile = Math.Max(0, (int)(point.Y / CellHeight)) * columns + column;
            // As linhas contam um par como uma só; os blocos, como duas.
            for (index = 0; index < rows.Count && tile >= rows[index].Length; index++) tile -= rows[index].Length;
        }
        else
        {
            var section = slots.FindAll(s => s.Tabs.Length > 0 && s.Look.IsPinned == isPinned);
            var gap = section.Find(s => IsAlone(s.Tabs, moved));
            var length = isTop ? (isPinned ? TopTile : TopTab) + TopSpacing : TabHeight + Spacing;
            index = IndexAt([.. section.Where(s => s != gap).Select(s => isTop
                    ? (s.Place.Left, s.Place.Right + TopSpacing) : (s.Place.Top, s.Place.Bottom + Spacing))],
                gap is null ? null : isTop ? gap.Place.Left : gap.Place.Top, length, isTop ? point.X : point.Y);
        }
        // Ao lado do próprio par, ela continua nele.
        if (rows.FindIndex(r => r.Contains(store.PartnerOf(moved))) is >= 0 and var own && (index == own || index == own + 1)) return null;
        return new(isPinned, index);
    }

    /// As fixadas vão do começo da lista até a linha ou, no topo, até o fim da última delas.
    bool IsPinnedAt(Point point)
    {
        if (!isTop) return slots.Find(s => s.Look.Part == "line") is { } line && point.Y <= line.Place.Bottom + 6;
        if (slots.FindLast(s => s.Tabs.Length > 0 && s.Look.IsPinned) is { } last) return point.X <= last.Place.Right + TopSpacing;
        return KeepsPinned && point.X <= TopTile + TopSpacing;
    }

    /// Quantas linhas ficam antes da arrastada, com o mouse nesta posição. `gap` é onde está o vão dela, e
    /// `length`, o tamanho dele. A conta deixa o vão embaixo do mouse: sem isso, ele iria e voltaria sem parar
    /// entre duas linhas de tamanhos diferentes.
    static int IndexAt(List<(double Start, double End)> rows, double? gap, double length, double mouse) =>
        rows.Count(r => mouse >= (r.Start > gap ? r.End - length : r.Start + length));

    /// Roda ao abrir, só na versão de depuração: para o app se a conta quebrar.
    [Conditional("DEBUG")]
    public static void Check()
    {
        // Três linhas, com o vão de 35 entre a primeira e um par de 41.
        List<(double, double)> rows = [(0, 35), (70, 111), (111, 146)];
        Debug.Assert(IndexAt(rows, 35, 35, 50) == 1, "TabBoard: parada no vão");
        Debug.Assert(IndexAt(rows, 35, 35, 72) == 1, "TabBoard: ainda não passou do par");
        Debug.Assert(IndexAt(rows, 35, 35, 80) == 2, "TabBoard: passou do par");
        Debug.Assert(IndexAt([(0, 35), (35, 76), (111, 146)], 76, 35, 80) == 2, "TabBoard: não volta sozinha");
        Debug.Assert(IndexAt(rows, 35, 35, 10) == 0, "TabBoard: antes da primeira");
        Debug.Assert(IndexAt(rows, 35, 35, 500) == 3, "TabBoard: no fim");
        Debug.Assert(IndexAt([], null, 35, 10) == 0, "TabBoard: seção vazia");
        Debug.Assert(Columns(Preferences.DefaultSidebarWidth) == 4, "TabBoard: quatro colunas na largura normal");
    }
}
