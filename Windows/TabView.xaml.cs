using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Brisa;

/// Uma aba: linha com ícone e título, ou bloco só com o ícone. Clique, botão do meio, menu e arrasto
/// são os mesmos nos dois formatos.
partial class TabView : UserControl
{
    /// Aba sendo arrastada agora, de qualquer janela. O arrasto não sai do Brisa: solta fora dele,
    /// a aba ganha uma janela.
    public static Tab? Dragged { get; private set; }
    /// Um arrasto começou ou terminou.
    public static event Action? DragChanged;

    readonly BrowserStore store;
    readonly Tab tab;
    /// Abas lado a lado (no topo ou fixadas em grade) reordenam pela esquerda; em lista, por cima.
    readonly bool isHorizontal;
    Point? pressed;
    /// A pessoa desistiu do arrasto com Esc.
    bool wasCancelled;

    public TabView(BrowserStore store, Tab tab, bool isTile, bool isHorizontal, double height, bool showsSplit)
    {
        InitializeComponent();
        this.store = store;
        this.tab = tab;
        this.isHorizontal = isHorizontal;
        DataContext = tab;
        Height = height;
        ContextMenu = new ContextMenu();
        Ui.Watch(ContextMenu);

        var badge = isTile ? TileBadge : RowBadge;
        badge.Foreground = store.SpaceOf(tab)?.Brush;
        badge.Visibility = showsSplit ? Visibility.Visible : Visibility.Collapsed;
        if (isTile)
        {
            Row.Visibility = Visibility.Collapsed;
            Tile.Visibility = TileIcon.Visibility = Visibility.Visible;
            if (height <= 36) TileIcon.Width = TileIcon.Height = 16;
        }
        CloseButton.Content = tab.IsPinned ? "\uE738" : "\uE711";
        CloseButton.ToolTip = tab.IsPinned ? "Descarregar aba" : "Fechar aba (Ctrl+W)";

        if (isHorizontal) DropLine.Width = 2;
        else DropLine.Height = 2;
    }

    void OnClose(object sender, RoutedEventArgs e) => store.Close(tab);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        pressed = e.GetPosition(this);
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (pressed is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
        var move = e.GetPosition(this) - start;
        if (Math.Abs(move.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(move.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        pressed = null;
        ReleaseMouseCapture();
        wasCancelled = false;
        // Com o teclado na página, que é de outro processo, o arrasto não veria o Esc.
        var focused = Keyboard.FocusedElement;
        Window.GetWindow(this)?.Focus();
        Dragged = tab;
        DragChanged?.Invoke();
        try
        {
            DragDrop.DoDragDrop(this, new DataObject("Brisa.Aba", tab.Title), DragDropEffects.Move);
        }
        catch (COMException)
        {
            // O Windows recusou o arrasto: a aba fica onde estava.
            wasCancelled = true;
        }
        var isAway = !wasCancelled && store.IsDragAway();
        Dragged = null;
        DragChanged?.Invoke();
        // O WPF não vê quando o teclado está na página: responde que não está em lugar nenhum.
        (focused ?? store.SelectedTab?.View)?.Focus();
        if (isAway) Dispatcher.BeginInvoke(() => store.OpenApart(tab));
    }

    protected override void OnQueryContinueDrag(QueryContinueDragEventArgs e)
    {
        base.OnQueryContinueDrag(e);
        if (e.EscapePressed) wasCancelled = true;
    }

    /// Fora do Brisa, o Windows mostraria o sinal de proibido, mas soltar ali abre uma janela.
    protected override void OnGiveFeedback(GiveFeedbackEventArgs e)
    {
        base.OnGiveFeedback(e);
        if (!store.IsDragAway()) return;
        e.UseDefaultCursors = false;
        e.Handled = true;
        Mouse.SetCursor(Cursors.Hand);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        ReleaseMouseCapture();
        // Soltar fora da aba cancela, como em qualquer botão.
        if (pressed != null && InputHitTest(e.GetPosition(this)) != null) store.Select(tab);
        pressed = null;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.ChangedButton != MouseButton.Middle) return;
        e.Handled = true;
        store.Close(tab);
    }

    protected override void OnContextMenuOpening(ContextMenuEventArgs e) => FillMenu(ContextMenu!);

    /// Menu do clique direito, igual em todos os formatos de aba. Montado ao abrir.
    void FillMenu(ContextMenu menu)
    {
        menu.Items.Clear();
        void Add(string title, Action action) => menu.Items.Add(Ui.Item(title, action));

        Add(tab.IsPinned ? "Desafixar" : "Fixar", () => store.TogglePin(tab));
        if (tab.IsPinned && tab.HomeUrl != null && tab.HomeUrl != tab.Url)
        {
            Add("Voltar ao endereço fixado", () => store.ReturnHome(tab));
            Add("Fixar no endereço atual", () => store.UpdateHome(tab));
        }
        if (tab.Url is { } url)
        {
            Add("Duplicar", () => store.NewTab(url, after: tab));
            Add("Copiar endereço", () => Commands.Copy(url));
        }
        if (store.PartnerOf(tab) != null) Add("Desfazer divisão", () => store.Unsplit(tab));
        else if (store.SelectedTab is { } selected && selected != tab) Add("Dividir tela com a aba atual", () => store.Split(selected, tab));

        var targets = store.Spaces.Where(s => s != store.CurrentSpace && !s.IsPrivate).ToList();
        if (targets.Count > 0 && !store.IsPrivate(tab))
        {
            var move = new MenuItem { Header = "Mover para o perfil" };
            foreach (var space in targets) move.Items.Add(Ui.Item(space.Name, () => store.Move(tab, space), icon: Ui.Badge(space, 16)));
            menu.Items.Add(move);
        }
        menu.Items.Add(new Separator());
        Add(tab.IsPinned ? "Descarregar" : "Fechar", () => store.Close(tab));
    }

    // MARK: Arrastar

    /// O começo da aba (em cima, ou à esquerda) põe a arrastada antes dela; o resto divide a tela.
    /// Uma que vem da outra seção, ou de outra janela, só entra na lista, antes ou depois: arrastar
    /// para as fixadas fixa, e para fora delas desafixa.
    DropPlace PlaceOf(Tab moved, DragEventArgs e)
    {
        var point = e.GetPosition(this);
        var position = isHorizontal ? point.X / Math.Max(ActualWidth, 1) : point.Y / Math.Max(ActualHeight, 1);
        if (moved.IsPinned != tab.IsPinned || moved.Owner != store) return position < 0.5 ? DropPlace.Before : DropPlace.After;
        return position < 0.35 ? DropPlace.Before : DropPlace.Split;
    }

    protected override void OnDragOver(DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (Dragged is not { } moved || moved == tab || !store.CanTake(moved)) return;
        e.Effects = DragDropEffects.Move;
        var place = PlaceOf(moved, e);
        DropSplit.Visibility = place == DropPlace.Split ? Visibility.Visible : Visibility.Collapsed;
        DropLine.Visibility = place == DropPlace.Split ? Visibility.Collapsed : Visibility.Visible;
        if (isHorizontal) DropLine.HorizontalAlignment = place == DropPlace.After ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        else DropLine.VerticalAlignment = place == DropPlace.After ? VerticalAlignment.Bottom : VerticalAlignment.Top;
    }

    void HideDrop() => DropSplit.Visibility = DropLine.Visibility = Visibility.Collapsed;

    protected override void OnDragLeave(DragEventArgs e) => HideDrop();

    protected override void OnDrop(DragEventArgs e)
    {
        e.Handled = true;
        HideDrop();
        if (Dragged is not { } moved || moved == tab) return;
        var place = PlaceOf(moved, e);
        // A lista é refeita: espera o arrasto terminar para não apagar quem o começou.
        Dispatcher.BeginInvoke(() => store.DropTab(moved, tab, place));
    }

    /// Aceita abas soltas no espaço vazio de uma lista. `isPinned` diz se aquele ponto é das fixadas.
    public static void AcceptOutside(FrameworkElement list, BrowserStore store, Func<DragEventArgs, bool> isPinned)
    {
        list.AllowDrop = true;
        list.DragOver += (_, e) =>
        {
            e.Effects = Dragged is { } moved && store.CanTake(moved) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        list.Drop += (_, e) =>
        {
            e.Handled = true;
            if (Dragged is not { } moved) return;
            var pins = isPinned(e);
            list.Dispatcher.BeginInvoke(() => store.DropInSection(moved, pins));
        };
    }
}
