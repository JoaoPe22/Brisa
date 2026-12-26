using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Brisa;

enum SettingsPane { General, Appearance, Tabs, Profiles, Privacy, Extensions, Shortcuts }

class SettingsWindow : Window
{
    static readonly (SettingsPane Pane, string Title, string Symbol)[] Panes =
    [
        (SettingsPane.General, "Geral", "\uE713"),
        (SettingsPane.Appearance, "Aparência", "\uE790"),
        (SettingsPane.Tabs, "Abas", "\uE8A0"),
        (SettingsPane.Profiles, "Perfis", "\uE77B"),
        (SettingsPane.Privacy, "Privacidade", "\uEA18"),
        (SettingsPane.Extensions, "Extensões", "\uEA86"),
        (SettingsPane.Shortcuts, "Atalhos", "\uE765"),
    ];

    readonly BrowserStore store;
    readonly MainWindow main;
    readonly Updater updater;
    readonly Preferences prefs;
    readonly ListBox list = new() { Width = 180, Margin = new(8), BorderThickness = new(0), Background = Brushes.Transparent };
    readonly ScrollViewer scroller = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
    Space? edited;

    public SettingsWindow(BrowserStore store, MainWindow main, Updater updater)
    {
        this.store = store;
        this.main = main;
        this.updater = updater;
        prefs = store.Prefs;
        edited = store.CurrentSpace;
        Title = "Ajustes do Brisa";
        Width = 800;
        Height = 600;
        MinWidth = 700;
        MinHeight = 480;
        FontSize = 13;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        foreach (var (pane, title, symbol) in Panes)
        {
            var icon = Ui.Icon(symbol, 15);
            icon.Margin = new(0, 0, 10, 0);
            list.Items.Add(new ListBoxItem
            {
                Tag = pane,
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, new TextBlock { Text = title } } },
            });
        }
        list.SelectionChanged += (_, _) =>
        {
            Rebuild();
            scroller.ScrollToTop();
        };
        DockPanel.SetDock(list, Dock.Left);
        Content = new DockPanel { Children = { list, scroller } };

        store.Extensions.Changed += OnExtensionsChanged;
        Closed += (_, _) => store.Extensions.Changed -= OnExtensionsChanged;
        // Ao voltar das Configurações do Windows, o Brisa pode já ser o padrão.
        Activated += (_, _) => { if (Pane == SettingsPane.General) Rebuild(); };
        PreviewKeyDown += (_, e) =>
        {
            // Ctrl+W nos Ajustes fecha os Ajustes, não a aba atrás deles.
            var closes = e.Key == Key.Escape || (e.Key == Key.W && Keyboard.Modifiers == ModifierKeys.Control);
            if (!closes || Keyboard.FocusedElement is ComboBoxItem) return;
            e.Handled = true;
            Close();
        };
    }

    SettingsPane Pane => list.SelectedItem is ListBoxItem { Tag: SettingsPane pane } ? pane : SettingsPane.General;

    public void Open(SettingsPane pane) => list.SelectedIndex = Array.FindIndex(Panes, p => p.Pane == pane);

    void OnExtensionsChanged() { if (Pane == SettingsPane.Extensions) Rebuild(); }

    void Rebuild()
    {
        var panel = new StackPanel { Margin = new(8, 16, 24, 24) };
        switch (Pane)
        {
            case SettingsPane.General: General(panel); break;
            case SettingsPane.Appearance: Appearance(panel); break;
            case SettingsPane.Tabs: Tabs(panel); break;
            case SettingsPane.Profiles: Profiles(panel); break;
            case SettingsPane.Privacy: Privacy(panel); break;
            case SettingsPane.Extensions: Extensions(panel); break;
            case SettingsPane.Shortcuts: Shortcuts(panel); break;
        }
        scroller.Content = panel;
    }

    // MARK: Peças

    /// Um grupo de linhas em um cartão, com título em cima e explicação embaixo.
    static void Section(Panel panel, string? title, string? footer, params UIElement[] rows)
    {
        if (title != null) panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new(4, 0, 0, 6) });
        var stack = new StackPanel();
        foreach (var row in rows)
        {
            if (stack.Children.Count > 0)
            {
                var line = new Border { Height = 1 };
                line.SetResourceReference(Border.BackgroundProperty, "DividerStrokeColorDefaultBrush");
                stack.Children.Add(line);
            }
            stack.Children.Add(row);
        }
        var card = new Border { CornerRadius = new(8), BorderThickness = new(1), Padding = new(14, 2, 14, 2), Child = stack };
        card.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        panel.Children.Add(card);
        var note = Ui.Secondary(footer ?? "");
        note.Margin = new(4, 6, 4, 16);
        panel.Children.Add(note);
    }

    static FrameworkElement Row(object label, FrameworkElement control)
    {
        control.VerticalAlignment = VerticalAlignment.Center;
        control.Margin = new(12, 0, 0, 0);
        DockPanel.SetDock(control, Dock.Right);
        var text = label as UIElement ?? new TextBlock { Text = (string)label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        // O leitor de tela diz o nome do ajuste junto com o controle dele.
        if (label is string name && control is not Button) System.Windows.Automation.AutomationProperties.SetName(control, name);
        return new DockPanel { MinHeight = 44, Children = { control, text } };
    }

    static FrameworkElement Toggle(string label, bool value, Action<bool> set, bool isEnabled = true)
    {
        var box = new CheckBox { IsChecked = value, IsEnabled = isEnabled, MinWidth = 0 };
        box.Click += (_, _) => set(box.IsChecked == true);
        return Row(label, box);
    }

    static FrameworkElement Picker<T>(string label, T value, Action<T> set, params (string Title, T Value)[] options)
    {
        var box = new ComboBox { MinWidth = 160 };
        foreach (var option in options) box.Items.Add(option.Title);
        box.SelectedIndex = Array.FindIndex(options, o => Equals(o.Value, value));
        box.SelectionChanged += (_, _) => set(options[box.SelectedIndex].Value);
        return Row(label, box);
    }

    static FrameworkElement Action(object label, string title, Action action, bool isEnabled = true)
    {
        var button = new Button { Content = title, IsEnabled = isEnabled };
        button.Click += (_, _) => action();
        return Row(label, button);
    }

    // MARK: Painéis

    void General(Panel panel)
    {
        var isDefault = DefaultBrowser.IsDefault;
        Section(panel, "Navegador padrão", null,
            Action(isDefault ? "O Brisa é o navegador padrão." : "Links de outros apps abrem em outro navegador.", "Tornar padrão…", MakeDefault, !isDefault),
            Toggle("Abrir links de outros apps na janela rápida", prefs.LinksInLittleWindow, on => prefs.LinksInLittleWindow = on));
        if (updater.IsAvailable)
            Section(panel, "Atualizações",
                "Uma vez por dia, o Brisa consulta o endereço onde as versões novas são publicadas. Nada sobre a sua navegação é enviado. Antes de instalar, ele confere a assinatura de cada versão.",
                Toggle("Procurar atualizações automaticamente", updater.ChecksAutomatically, on => updater.ChecksAutomatically = on),
                Action($"Versão {Updater.Version}", "Procurar agora", updater.Check));
        Section(panel, "Pesquisa", null,
            Picker("Buscador", prefs.SearchEngine, value => prefs.SearchEngine = value,
                ("Google", SearchEngine.Google), ("DuckDuckGo", SearchEngine.DuckDuckGo)));
        Section(panel, "Importar e exportar", null,
            Action("Arquivo com links", "Importar…", main.Commands.ImportLinks),
            Action("Perfis e abas do Brisa, em Markdown", "Exportar…", main.Commands.ExportTabs));
    }

    static void MakeDefault()
    {
        try
        {
            DefaultBrowser.Register();
            DefaultBrowser.OpenWindowsSettings();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException or System.ComponentModel.Win32Exception)
        {
            Dialogs.Show("Não foi possível registrar o Brisa", e.Message);
        }
    }

    void Appearance(Panel panel)
    {
        Section(panel, null, null,
            Picker("Tema", prefs.Theme, value => prefs.Theme = value,
                ("Igual ao Windows", Theme.System), ("Claro", Theme.Light), ("Escuro", Theme.Dark)),
            Toggle("Usar a cor do perfil na janela", prefs.TintWindow, on => prefs.TintWindow = on),
            Toggle("Página em cartão arredondado", prefs.FloatingPage, on => prefs.FloatingPage = on));
        Section(panel, null,
            "Desligue se o PC engasgar ao abrir a barra lateral. Desligar os efeitos de animação, na Acessibilidade do Windows, também desliga.",
            Toggle("Animações", prefs.Animations, on => prefs.Animations = on));
    }

    void Tabs(Panel panel)
    {
        Section(panel, null, null,
            Picker("Posição das abas", prefs.TabLayout, value =>
                {
                    prefs.TabLayout = value;
                    Rebuild();
                },
                ("Lateral", TabLayout.Sidebar), ("Topo", TabLayout.Top)),
            Toggle("Abas fixadas em grade de ícones", prefs.PinnedGrid, on => prefs.PinnedGrid = on, isEnabled: prefs.TabLayout == TabLayout.Sidebar));
        Section(panel, null,
            "Abas suspensas liberam memória e voltam ao clicar, como estavam. As que tocam mídia, usam câmera ou podem enviar notificações continuam ativas.",
            Picker("Suspender abas inativas", prefs.SuspendMinutes, value => prefs.SuspendMinutes = value,
                ("Após 5 minutos", 5), ("Após 10 minutos", 10), ("Após 30 minutos", 30), ("Após 60 minutos", 60), ("Nunca", 0)));
    }

    void Privacy(Panel panel)
    {
        Section(panel, null,
            "Usa as listas EasyList e EasyPrivacy, baixadas de easylist.to toda semana. Se um site não funcionar direito, clique no escudo ao lado do endereço.",
            Toggle("Bloquear anúncios e rastreadores", prefs.BlockerEnabled, _ => store.ToggleBlocker()));
        Section(panel, null,
            "Vale para todos os perfis. Ao escolher um prazo, as páginas mais antigas são apagadas na hora.",
            Picker("Guardar histórico", prefs.HistoryDays, value => prefs.HistoryDays = value,
                ("Sem prazo", 0), ("Por 1 ano", 365), ("Por 3 meses", 90), ("Por 1 mês", 30)));
        Section(panel, null,
            "Desligado, nada do que você digita nos sites é guardado. Ligado, o WebView2 sugere nomes, e-mails e endereços já usados, e os guarda neste PC sem criptografia. Desligar apaga os que já estavam guardados. Senhas nunca são salvas.",
            Toggle("Guardar dados de formulários", prefs.SavesForms, store.SetSavesForms));
        var sites = new StackPanel();
        panel.Children.Add(sites);
        ShowNotifyingSites(sites);
        Section(panel, null, null,
            Action($"Histórico, cookies, cache e formulários do perfil “{store.CurrentSpace.Name}”", "Limpar…", main.Commands.ClearData));
        Section(panel, "Dados enviados à Microsoft",
            "As páginas são abertas pelo WebView2, da Microsoft, que inclui o Microsoft Defender SmartScreen. Para avisar de sites e downloads perigosos, ele coleta e envia à Microsoft informações suas, como endereços de sites e dados dos arquivos baixados. "
            + "O WebView2 também envia dados de diagnóstico, conforme a escolha feita nas Configurações do Windows, em Privacidade e segurança > Diagnóstico e comentários. O Brisa não recebe nada disso.",
            Action("Política de Privacidade da Microsoft", "Abrir", () =>
            {
                store.NewTab("https://aka.ms/privacy");
                main.BringToFront();
            }));
    }

    /// A lista vem do motor, que responde depois de o painel já estar na tela.
    async void ShowNotifyingSites(Panel panel)
    {
        var space = store.CurrentSpace;
        var sites = await store.NotifyingSites(space);
        if (sites is { Count: > 0 })
            Section(panel, "Notificações", $"Ligado, o site pode enviar notificações no perfil “{space.Name}”.",
                [.. sites.Select(s => Toggle(s.Origin, s.IsAllowed, on => store.SetNotifies(space, s.Origin, on)))]);
        else
            Section(panel, "Notificações",
                sites is null ? $"Abra uma página do perfil “{space.Name}” para ver os sites dele." : "Cada site pergunta uma vez se pode enviar notificações, e a resposta aparece aqui.",
                Row("Nenhum site na lista.", new TextBlock()));
    }

    void Shortcuts(Panel panel)
    {
        foreach (var group in main.Commands.All.Select(c => c.Group).Distinct())
        {
            var rows = main.Commands.All.Where(c => c.Group == group && c.Keys.Length > 0).Select(c => (c.Title, Keys: c.Keys.Replace(" | ", " ou ")))
                .Concat(Commands.Gestures.Where(g => g.Group == group).Select(g => (g.Title, g.Keys)));
            Section(panel, group, null, [.. rows.Select(r => Row(r.Title.TrimEnd('…'), new TextBlock { Text = r.Keys }))]);
        }
    }

    // MARK: Perfis

    void Profiles(Panel panel)
    {
        var profiles = store.Spaces.Where(s => !s.IsPrivate).ToList();
        if (edited is null || !profiles.Contains(edited)) edited = profiles.FirstOrDefault();

        var blocks = new WrapPanel { Margin = new(0, 0, 0, 12) };
        foreach (var space in profiles)
            blocks.Children.Add(Block(Ui.Badge(space, 40), space.Name, Ui.Alpha(space.Tint, space == edited ? 0.20 : 0.08),
                space == edited ? space.Tint : Colors.Transparent, () =>
                {
                    edited = space;
                    Rebuild();
                }));
        blocks.Children.Add(Block(new Border { Width = 40, Height = 40, Child = Ui.Icon("\uE710", 18) }, "Novo perfil",
            Ui.Alpha(Colors.Gray, 0.08), Colors.Transparent, () =>
            {
                if (Dialogs.Text("Nome do novo perfil", "Criar") is not { } name) return;
                store.AddSpace(name);
                edited = store.CurrentSpace;
                Rebuild();
            }));
        panel.Children.Add(blocks);
        if (edited != null) ProfileEditor(panel, edited, canDelete: profiles.Count > 1);
    }

    static Button Block(UIElement badge, string name, Color fill, Color stroke, Action action)
    {
        var button = new Button
        {
            Margin = new(0, 0, 10, 10),
            Padding = new(0),
            Content = new Border
            {
                Width = 104,
                Height = 92,
                CornerRadius = new(8),
                BorderThickness = new(2),
                BorderBrush = new SolidColorBrush(stroke),
                Background = new SolidColorBrush(fill),
                Child = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new(8, 0, 8, 0),
                    Children =
                    {
                        badge,
                        new TextBlock { Text = name, FontSize = 12, Margin = new(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                    },
                },
            },
        };
        button.SetResourceReference(StyleProperty, "PlainButton");
        System.Windows.Automation.AutomationProperties.SetName(button, name);
        button.Focusable = true;
        button.Click += (_, _) => action();
        return button;
    }

    void ProfileEditor(Panel panel, Space space, bool canDelete)
    {
        var name = new TextBox { Text = space.Name, Width = 220 };
        name.TextChanged += (_, _) =>
        {
            space.Name = name.Text;
            store.SpaceEdited();
        };
        // O bloco com o nome, em cima, acompanha quando a pessoa termina de digitar.
        name.LostKeyboardFocus += (_, _) => { if (Pane == SettingsPane.Profiles && IsActive) Dispatcher.BeginInvoke(Rebuild); };

        var colors = new StackPanel { Orientation = Orientation.Horizontal };
        for (var i = 0; i < Space.Colors.Length; i++)
        {
            var color = Space.Colors[i];
            var mark = Ui.Icon(space.Color == color ? "\uE73E" : "", 10);
            mark.Foreground = Brushes.White;
            colors.Children.Add(Choice(new Border
            {
                Width = 20, Height = 20, CornerRadius = new(10), Child = mark,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)),
            }, Space.ColorNames[i], () => space.Color = color));
        }
        var symbols = new WrapPanel { Width = 232 };
        foreach (var symbol in Space.Symbols)
            symbols.Children.Add(Choice(new Border
            {
                Width = 28, Height = 26, CornerRadius = new(6), Child = Ui.Icon(symbol),
                Background = new SolidColorBrush(Ui.Alpha(space.Tint, space.Symbol == symbol ? 0.3 : 0)),
            }, null, () => space.Symbol = symbol));

        Section(panel, null, null, Row("Nome", name), Row("Cor", colors), Row("Ícone", symbols));
        Section(panel, null, "Ligado, este perfil tem cookies, contas e histórico separados. Ao mudar, as páginas abertas nele são recarregadas.",
            Toggle("Logins próprios", space.HasOwnLogins, on => store.SetOwnLogins(space, on)));
        Section(panel, null, null, Action("Fecha as abas do perfil e o apaga", "Excluir perfil…", () => Delete(space), canDelete));

        Button Choice(UIElement content, string? help, Action choose)
        {
            var button = new Button { Content = content, ToolTip = help, Padding = new(2) };
            button.SetResourceReference(StyleProperty, "PlainButton");
            button.Focusable = true;
            if (help != null) System.Windows.Automation.AutomationProperties.SetName(button, help);
            button.Click += (_, _) =>
            {
                choose();
                store.SpaceEdited();
                Rebuild();
            };
            return button;
        }
    }

    void Delete(Space space)
    {
        var extra = space.HasOwnLogins ? " Os logins e o histórico deste perfil também serão apagados." : "";
        if (!Dialogs.Confirm($"Excluir “{space.Name}”?", $"{space.Tabs.Count} abas serão fechadas.{extra} Não dá para desfazer.", "Excluir")) return;
        store.DeleteSpace(space);
        Rebuild();
    }

    // MARK: Extensões

    void Extensions(Panel panel)
    {
        var manager = store.Extensions;
        List<UIElement> rows = [.. manager.Installed.Select(item => ExtensionRow(manager, item))];
        if (rows.Count == 0) rows.Add(Row("Nenhuma extensão instalada.", new Border()));
        Section(panel, null,
            "São as extensões do Chrome, rodando no motor do Edge. As que dependem só do clique no ícone, sem abrir uma janelinha, não respondem ao clique. Elas não rodam nas abas anônimas.",
            [.. rows]);
        Section(panel, null, manager.IsInstalling ? "Baixando…" : null,
            Action("Da Chrome Web Store", "Adicionar…", () =>
            {
                if (Dialogs.Text("Link da extensão na Chrome Web Store", "Adicionar") is { } link) _ = manager.InstallFromStore(link);
            }, !manager.IsInstalling),
            Action("Arquivo .zip ou .crx", "Escolher…", () =>
            {
                var panel = new Microsoft.Win32.OpenFileDialog { Filter = "Extensões (*.zip;*.crx)|*.zip;*.crx" };
                if (panel.ShowDialog(this) == true) _ = manager.Install(panel.FileName);
            }, !manager.IsInstalling),
            Action("Pasta com o manifest.json", "Escolher…", () =>
            {
                var panel = new Microsoft.Win32.OpenFolderDialog();
                if (panel.ShowDialog(this) == true) _ = manager.Install(panel.FolderName);
            }, !manager.IsInstalling));
    }

    FrameworkElement ExtensionRow(ExtensionManager manager, InstalledExtension item)
    {
        var name = item.Info?.Name ?? "Extensão";
        var title = new TextBlock { TextWrapping = TextWrapping.Wrap };
        title.Inlines.Add(name + "  ");
        title.Inlines.Add(new System.Windows.Documents.Run(item.Info?.Version ?? "") { FontSize = 11 });
        var text = new StackPanel { Margin = new(10, 6, 0, 6), VerticalAlignment = VerticalAlignment.Center, Children = { title } };
        if (item.Problem is { } problem) text.Children.Add(Ui.Secondary(problem, 11));
        FrameworkElement icon = item.Info?.Icon is { } image ? new Image { Source = image, Width = 28, Height = 28 } : Ui.Icon("\uEA86", 20);
        DockPanel.SetDock(icon, Dock.Left);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        if (item.Info?.OptionsPage != null && item.Problem is null)
        {
            var options = new Button { Content = "Opções", Margin = new(0, 0, 6, 0) };
            options.Click += (_, _) => ExtensionManager.OpenOptions(item, store);
            buttons.Children.Add(options);
        }
        var remove = new Button { Content = "Remover", Margin = new(0, 0, 10, 0) };
        remove.Click += (_, _) =>
        {
            if (Dialogs.Confirm($"Remover “{name}”?", "Os dados que ela guardou também serão apagados.", "Remover")) _ = manager.Remove(item);
        };
        buttons.Children.Add(remove);
        var toggle = new CheckBox { IsChecked = item.IsEnabled, MinWidth = 0, ToolTip = "Ligada" };
        System.Windows.Automation.AutomationProperties.SetName(toggle, $"{name} ligada");
        toggle.Click += (_, _) => _ = manager.SetEnabled(item, toggle.IsChecked == true);
        buttons.Children.Add(toggle);
        return Row(new DockPanel { Children = { icon, text } }, buttons);
    }
}
