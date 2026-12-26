using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Wpf;

namespace Brisa;

/// Janela rápida, como o Little Arc: uma página só, fora das listas de abas.
/// Fechar a descarta; Ctrl+O a leva para o perfil, sem recarregar.
class LittleWindow : Window
{
    readonly BrowserStore store;
    readonly MainWindow main;
    readonly PaneHeader header = new() { Margin = new(8, 0, 8, 0) };
    readonly Grid page = new();
    readonly StackPanel moveButtons = new() { Orientation = Orientation.Horizontal, Margin = new(6, 0, 0, 0) };
    readonly FullScreen fullScreen;
    readonly WindowButtons buttons = new();
    CommandBar? commandBar;

    public Little Little { get; }
    Tab Tab => Little.Tab;

    public LittleWindow(BrowserStore store, MainWindow main, Little little)
    {
        this.store = store;
        this.main = main;
        Little = little;
        fullScreen = new(this);
        Width = 900;
        Height = 680;
        MinWidth = 480;
        MinHeight = 320;
        FontSize = 13;
        Placement();

        header.Setup(store, EditAddress, main.OpenSettings, extra: moveButtons);
        DockPanel.SetDock(header, Dock.Top);
        // A janela precisa receber o teclado mesmo sem página, para o Esc e os atalhos.
        page.Focusable = true;
        page.FocusVisualStyle = null;
        Content = new Grid { Children = { new DockPanel { Children = { header, page } }, buttons } };
        _ = new WindowFrame(this, buttons);
        MakeRoom();

        Tab.PropertyChanged += OnTabChanged;
        PreviewKeyDown += main.Commands.OnKey;
        Closed += (_, _) =>
        {
            Tab.PropertyChanged -= OnTabChanged;
            store.LittleDidClose(Little);
        };
        Loaded += (_, _) => { if (Tab.Url is null && Tab.View is null) EditAddress(); };
        Refresh();
    }

    /// Com outra janela rápida aberta, abre um pouco abaixo dela em vez de cobri-la.
    void Placement()
    {
        if (Application.Current.Windows.OfType<LittleWindow>().LastOrDefault(w => w != this && w.IsVisible) is { } last)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            (Left, Top, Width, Height) = (last.Left + 24, last.Top + 24, last.Width, last.Height);
        }
        else if (!Native.Restore(this, store.Prefs.LittleBounds)) WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }

    void OnTabChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Tab.Title) or nameof(Tab.Url)) Refresh();
    }

    public void Refresh()
    {
        Title = Tab.Title;
        header.Show(Tab, store.FindingTab == Tab);
        Background = main.WindowBrush(Little.Space);

        moveButtons.Children.Clear();
        var move = new Button { Content = $"Abrir em {Little.Space.Name}", ToolTip = "Abrir como aba (Ctrl+O)", IsEnabled = Tab.Url != null };
        move.Click += (_, _) => store.MoveLittle(Little, Little.Space);
        moveButtons.Children.Add(move);
        // O clique leva ao perfil da janela; a seta mostra os outros.
        var targets = store.Spaces.Where(s => s.IsPrivate == Little.Space.IsPrivate && s != Little.Space).ToList();
        if (targets.Count == 0) return;
        Button? more = null;
        more = Ui.IconButton("\uE70D", "Abrir em outro perfil", () =>
        {
            var menu = new ContextMenu();
            foreach (var target in targets) menu.Items.Add(Ui.Item(target.Name, () => store.MoveLittle(Little, target), icon: Ui.Badge(target, 16)));
            Ui.Open(menu, more!);
        });
        more.IsEnabled = Tab.Url != null;
        moveButtons.Children.Add(more);
    }

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
        Activate();
    }

    // MARK: Página

    public void Host(WebView2 view)
    {
        page.Children.Clear();
        page.Children.Add(view);
        Native.Round(view, 0);
        view.Margin = new(0);
        view.Visibility = Visibility.Visible;
        FocusPage();
    }

    public void Unhost(WebView2 view) => page.Children.Remove(view);

    void FocusPage()
    {
        if (commandBar is null) (Tab.View as UIElement ?? page).Focus();
    }

    public void SetPageFullScreen(bool isOn)
    {
        header.Visibility = isOn ? Visibility.Collapsed : Visibility.Visible;
        fullScreen.Set(isOn);
        MakeRoom();
    }

    public void ToggleFullScreen()
    {
        fullScreen.Set(!fullScreen.IsOn);
        MakeRoom();
    }

    /// Os botões da janela ficam na linha do endereço, menos na tela cheia.
    void MakeRoom()
    {
        buttons.Visibility = fullScreen.IsOn ? Visibility.Collapsed : Visibility.Visible;
        header.EndRoom = fullScreen.IsOn ? 0 : WindowButtons.TotalWidth;
    }

    public void FocusFind() => header.FocusFind();

    // MARK: Endereço

    public void EditAddress()
    {
        if (commandBar != null) return;
        var bar = commandBar = new CommandBar(store, this, CommandMode.EditAddress, Tab.Url ?? "", Tab);
        bar.Closed += (_, _) => commandBar = null;
        bar.Submitted += Submit;
        bar.Chosen += Choose;
        bar.Cancelled += CancelEditing;
        bar.Show();
    }

    void Submit(string input)
    {
        if (AddressParser.Url(input) is { } url) store.Navigate(url, Tab);
        CancelEditing();
    }

    void Choose(Suggestion suggestion)
    {
        if (suggestion.Entry is { } entry)
        {
            Submit(entry.Url);
            return;
        }
        // A aba pode estar em outra janela, que então vem para a frente desta.
        main.BringToFront();
        store.Select(suggestion.Tab!);
        Close();
    }

    /// Esc sem página nenhuma fecha a janela: não sobra nada para mostrar.
    void CancelEditing()
    {
        commandBar = null;
        if (Tab.View is null) Close();
        else FocusPage();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (WindowState == WindowState.Normal && !fullScreen.IsOn)
        {
            store.Prefs.LittleBounds = [Left, Top, Width, Height];
            store.Prefs.Save();
        }
    }
}

/// Tela cheia: sem barra de título e por cima da barra de tarefas.
class FullScreen(Window window)
{
    (WindowStyle Style, WindowState State, ResizeMode Resize) before;

    public bool IsOn { get; private set; }

    public void Set(bool isOn)
    {
        if (isOn == IsOn) return;
        IsOn = isOn;
        if (isOn)
        {
            before = (window.WindowStyle, window.WindowState, window.ResizeMode);
            // Já maximizada, a janela não cobriria a barra de tarefas: volta ao normal antes.
            window.WindowState = WindowState.Normal;
            window.WindowStyle = WindowStyle.None;
            window.ResizeMode = ResizeMode.NoResize;
            window.WindowState = WindowState.Maximized;
        }
        else
        {
            window.WindowState = WindowState.Normal;
            window.WindowStyle = before.Style;
            window.ResizeMode = before.Resize;
            window.WindowState = before.State;
        }
    }
}
