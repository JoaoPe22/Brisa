using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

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
    /// De onde saiu a aba arrastada. Precisa continuar na janela até o fim: sem ela, o arrasto para.
    public static TabView? Source { get; private set; }
    /// Ponto da aba em que o mouse a pegou.
    public static Vector Grab { get; private set; }
    /// Conta o tempo do clique parado. É um só: não há duas abas apertadas ao mesmo tempo.
    static readonly DispatcherTimer holdTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    static TabView? held;

    readonly BrowserStore store;
    readonly Tab tab;
    readonly bool isTile, isTop;
    Point? pressed;
    /// O clique parado mostrou a prévia: soltar só a esconde.
    bool isPreviewing;
    /// A pessoa desistiu do arrasto com Esc.
    bool wasCancelled;

    static TabView() => holdTimer.Tick += (_, _) =>
    {
        holdTimer.Stop();
        held?.ShowPreview();
    };

    /// `isTop`: na fileira do topo, onde o bloco é menor.
    public TabView(BrowserStore store, Tab tab, bool isTile, bool isTop, bool showsSplit)
    {
        InitializeComponent();
        this.store = store;
        this.tab = tab;
        this.isTile = isTile;
        this.isTop = isTop;
        DataContext = tab;
        ContextMenu = new ContextMenu();
        Ui.Watch(ContextMenu);

        var badge = isTile ? TileBadge : RowBadge;
        badge.Foreground = store.SpaceOf(tab)?.Brush;
        badge.Visibility = showsSplit ? Visibility.Visible : Visibility.Collapsed;
        if (isTile)
        {
            Row.Visibility = Visibility.Collapsed;
            Tile.Visibility = TileIcon.Visibility = Visibility.Visible;
            if (isTop) TileIcon.Width = TileIcon.Height = 16;
        }
        CloseButton.Content = tab.IsPinned ? "\uE738" : "\uE711";
        CloseButton.ToolTip = tab.IsPinned ? "Descarregar aba" : "Fechar aba (Ctrl+W)";
    }

    public Tab Tab => tab;

    /// Destaca a aba: a arrastada vai dividir a tela com ela.
    public bool ShowsSplit { set => DropSplit.Visibility = value ? Visibility.Visible : Visibility.Collapsed; }

    /// Outra igual a esta, para seguir o mouse durante o arrasto.
    public TabView Copy() => new(store, tab, isTile, isTop, showsSplit: false) { Width = ActualWidth, Height = ActualHeight };

    void OnClose(object sender, RoutedEventArgs e) => store.Close(tab);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        pressed = e.GetPosition(this);
        CaptureMouse();
        e.Handled = true;
        isPreviewing = false;
        held = this;
        holdTimer.Start();
        // A prévia fica pronta enquanto o clique ainda é só um clique.
        store.RefreshPreview(tab);
    }

    void ShowPreview()
    {
        if (pressed is null) return;
        isPreviewing = true;
        TabPreview.Hold(this, tab, store);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        holdTimer.Stop();
        held = null;
        if (isPreviewing) TabPreview.Dismiss(fades: store.Prefs.Animates);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (pressed is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
        var move = e.GetPosition(this) - start;
        if (Math.Abs(move.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(move.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        pressed = null;
        ReleaseMouseCapture();
        // Apagada na lista, a aba aparece junto do mouse.
        (Source, Grab) = (this, (Vector)start);
        TabPreview.Follow(this, tab, store, Grab);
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
        TabPreview.Dismiss();
        Dragged = null;
        Source = null;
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
        var isAway = store.IsDragAway();
        if (!isAway && e.Effects == DragDropEffects.None) return;
        e.UseDefaultCursors = false;
        e.Handled = true;
        Mouse.SetCursor(isAway ? Cursors.Hand : Cursors.Arrow);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        ReleaseMouseCapture();
        // Soltar fora da aba cancela, como em qualquer botão.
        if (pressed != null && !isPreviewing && InputHitTest(e.GetPosition(this)) != null) store.Select(tab);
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
            Add("Copiar endereço", () => Commands.Copy(url, store.IsPrivate(tab)));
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
}
