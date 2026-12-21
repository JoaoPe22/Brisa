using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Brisa;

public partial class MainWindow : Window
{
    readonly Session session = Session.Load();
    /// Um ambiente só: todas as abas dividem o mesmo processo principal do motor.
    readonly Task<CoreWebView2Environment> environment = CoreWebView2Environment.CreateAsync(null, Session.EngineFolder);
    readonly Stack<string> closedUrls = new();
    /// Ctrl+T: o próximo endereço digitado abre numa aba nova.
    bool opensNewTab;

    Space CurrentSpace => session.Spaces[session.Current];
    Tab? CurrentTab => CurrentSpace.Tabs.ElementAtOrDefault(CurrentSpace.Selected);

    public MainWindow()
    {
        InitializeComponent();
        AddressParser.Check();
        if (session.Spaces.Count == 0) session.Spaces.Add(new Space());
        session.Current = Math.Clamp(session.Current, 0, session.Spaces.Count - 1);
        ShowSpace();
    }

    // MARK: Perfis

    void ShowSpace()
    {
        var color = (Color)ColorConverter.ConvertFromString(CurrentSpace.Color);
        Sidebar.Background = new SolidColorBrush(Color.FromArgb(0x26, color.R, color.G, color.B));
        SpaceName.Text = CurrentSpace.Name;
        TabList.ItemsSource = CurrentSpace.Tabs;
        RefreshSpaceBar();
        Show(CurrentTab);
    }

    void RefreshSpaceBar()
    {
        SpaceBar.Children.Clear();
        foreach (var space in session.Spaces)
        {
            var dot = new System.Windows.Shapes.Ellipse
            {
                Width = 14,
                Height = 14,
                Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(space.Color)),
            };
            var button = new Button { Content = dot, ToolTip = space.Name, Opacity = space == CurrentSpace ? 1 : 0.4 };
            button.Click += (_, _) =>
            {
                session.Current = session.Spaces.IndexOf(space);
                ShowSpace();
            };
            if (session.Spaces.Count > 1)
            {
                var delete = new MenuItem { Header = "Apagar perfil" };
                delete.Click += (_, _) => DeleteSpace(space);
                button.ContextMenu = new ContextMenu { Items = { delete } };
            }
            SpaceBar.Children.Add(button);
        }

        var add = new Button { Content = "+", ToolTip = "Novo perfil, com logins próprios" };
        add.Click += (_, _) => AddSpace();
        SpaceBar.Children.Add(add);
    }

    void AddSpace()
    {
        session.Spaces.Add(new Space
        {
            Name = $"Perfil {session.Spaces.Count + 1}",
            Color = Space.Colors[session.Spaces.Count % Space.Colors.Length],
            HasOwnLogins = true,
        });
        session.Current = session.Spaces.Count - 1;
        ShowSpace();
        SpaceName.Focus();
        SpaceName.SelectAll();
        session.Save();
    }

    void DeleteSpace(Space space)
    {
        var answer = MessageBox.Show(
            $"Apagar o perfil “{space.Name}” e fechar as abas dele?", "Brisa", MessageBoxButton.OKCancel);
        if (answer != MessageBoxResult.OK) return;

        // ponytail: os logins só são apagados se alguma aba do perfil estiver carregada;
        // senão ficam em EngineFolder. Para sempre apagar, carregar uma WebView2 do perfil aqui.
        if (space.HasOwnLogins)
            space.Tabs.Select(t => t.View?.CoreWebView2).FirstOrDefault(c => c != null)?.Profile.Delete();
        foreach (var tab in space.Tabs) Unload(tab);

        var current = CurrentSpace;
        session.Spaces.Remove(space);
        session.Current = Math.Max(0, session.Spaces.IndexOf(current));
        ShowSpace();
        session.Save();
    }

    void OnSpaceRenamed(object sender, TextChangedEventArgs e)
    {
        CurrentSpace.Name = SpaceName.Text;
        RefreshSpaceBar();
    }

    // MARK: Abas

    /// Mostra a aba (carregando-a, se preciso) e esconde as outras. Sem aba, espera um endereço.
    void Show(Tab? tab)
    {
        CurrentSpace.Selected = tab is null ? -1 : CurrentSpace.Tabs.IndexOf(tab);
        TabList.SelectedItem = tab;
        Address.Text = tab?.Url ?? "";
        if (tab is { View: null }) _ = Load(tab, CurrentSpace);

        foreach (WebView2 view in Pages.Children)
        {
            var visible = view == tab?.View;
            view.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            // Abas escondidas pedem ao motor para gastar menos memória.
            if (view.CoreWebView2 is { } core)
                core.MemoryUsageTargetLevel = visible
                    ? CoreWebView2MemoryUsageTargetLevel.Normal
                    : CoreWebView2MemoryUsageTargetLevel.Low;
        }

        opensNewTab = tab is null;
        if (tab is null) Address.Focus();
    }

    async Task<CoreWebView2?> Load(Tab tab, Space space)
    {
        var view = new WebView2();
        tab.View = view;
        Pages.Children.Add(view);
        try
        {
            var env = await environment;
            var options = env.CreateCoreWebView2ControllerOptions();
            // Perfis com logins próprios têm cookies e dados separados; os outros dividem o padrão.
            if (space.HasOwnLogins) options.ProfileName = space.Id.ToString("N");
            await view.EnsureCoreWebView2Async(env, options);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show(
                "Falta o WebView2 Runtime, da Microsoft. Baixe em https://go.microsoft.com/fwlink/p/?LinkId=2124703",
                "Brisa");
            return null;
        }
        catch (Exception) when (tab.View != view)
        {
            return null; // A aba foi fechada enquanto carregava.
        }
        if (tab.View != view) return null;

        var core = view.CoreWebView2;
        core.DocumentTitleChanged += (_, _) =>
            tab.Title = core.DocumentTitle is { Length: > 0 } title ? title : core.Source;
        core.SourceChanged += (_, _) =>
        {
            tab.Url = core.Source;
            if (tab == CurrentTab && !Address.IsKeyboardFocused) Address.Text = core.Source;
            session.Save();
        };
        core.NewWindowRequested += (_, e) => OpenPopup(tab, space, e);
        if (tab.Url is { } url) core.Navigate(url);
        return core;
    }

    /// Pop-ups e links com target=_blank viram uma aba ao lado da de origem, ainda ligada a ela:
    /// logins em pop-up continuam funcionando.
    async void OpenPopup(Tab opener, Space space, CoreWebView2NewWindowRequestedEventArgs e)
    {
        var deferral = e.GetDeferral();
        var tab = new Tab { Title = e.Uri };
        space.Tabs.Insert(space.Tabs.IndexOf(opener) + 1, tab);
        var loading = Load(tab, space); // Sem Url: a WebView2 do pop-up não pode navegar antes.
        space.Selected = space.Tabs.IndexOf(tab);
        session.Current = session.Spaces.IndexOf(space);
        ShowSpace();
        if (await loading is { } core) e.NewWindow = core;
        e.Handled = true;
        deferral.Complete();
    }

    void NewTab(string url)
    {
        var tab = new Tab { Url = url, Title = url };
        CurrentSpace.Tabs.Add(tab);
        Show(tab);
    }

    void StartNewTab()
    {
        opensNewTab = true;
        Address.Text = "";
        Address.Focus();
    }

    void Close(Tab tab)
    {
        var index = CurrentSpace.Tabs.IndexOf(tab);
        if (index < 0) return;
        if (tab.Url is { } url) closedUrls.Push(url);
        CurrentSpace.Tabs.RemoveAt(index);
        Unload(tab);
        var tabs = CurrentSpace.Tabs;
        Show(tabs.Count == 0 ? null : tabs[Math.Min(index, tabs.Count - 1)]);
        session.Save();
    }

    void Unload(Tab tab)
    {
        if (tab.View is not { } view) return;
        tab.View = null;
        Pages.Children.Remove(view);
        view.Dispose();
    }

    void Cycle(int step)
    {
        var tabs = CurrentSpace.Tabs;
        if (tabs.Count > 0) Show(tabs[((CurrentSpace.Selected + step) % tabs.Count + tabs.Count) % tabs.Count]);
    }

    // MARK: Eventos da janela

    void OnAddressKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            opensNewTab = false;
            Address.Text = CurrentTab?.Url ?? "";
            CurrentTab?.View?.Focus();
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Enter || AddressParser.Url(Address.Text) is not { } url) return;
        e.Handled = true;

        if (opensNewTab || CurrentTab is not { } tab)
        {
            NewTab(url);
        }
        else
        {
            tab.Url = url;
            tab.View?.CoreWebView2?.Navigate(url); // Ainda carregando: Load navega para tab.Url.
        }
        opensNewTab = false;
        CurrentTab?.View?.Focus();
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        // Só Ctrl (com ou sem Shift): Ctrl+Alt é o AltGr de teclados como o ABNT2.
        if ((Keyboard.Modifiers & ~ModifierKeys.Shift) != ModifierKeys.Control) return;
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

        switch (e.Key)
        {
            case Key.T when shift:
                if (closedUrls.TryPop(out var url)) NewTab(url);
                break;
            case Key.T:
                StartNewTab();
                break;
            case Key.W:
                if (CurrentTab is { } tab) Close(tab);
                break;
            case Key.L:
                Address.Focus();
                Address.SelectAll();
                break;
            case Key.Tab:
                Cycle(shift ? -1 : 1);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    void OnTabSelected(object sender, SelectionChangedEventArgs e)
    {
        if (TabList.SelectedItem is Tab tab && tab != CurrentTab) Show(tab);
    }

    void OnTabMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && ((FrameworkElement)sender).DataContext is Tab tab) Close(tab);
    }

    void OnCloseTab(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is Tab tab) Close(tab);
    }

    void OnNewTab(object sender, RoutedEventArgs e) => StartNewTab();
    void OnBack(object sender, RoutedEventArgs e) => CurrentTab?.View?.CoreWebView2?.GoBack();
    void OnForward(object sender, RoutedEventArgs e) => CurrentTab?.View?.CoreWebView2?.GoForward();
    void OnReload(object sender, RoutedEventArgs e) => CurrentTab?.View?.CoreWebView2?.Reload();
    void OnClosing(object? sender, CancelEventArgs e) => session.Save();
}
