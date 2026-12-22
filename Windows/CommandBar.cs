using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace Brisa;

enum CommandMode { NewTab, EditAddress, History }

/// Campo central de endereço e busca (Ctrl+T e Ctrl+L), e do histórico (Ctrl+H).
/// É uma janela própria porque a página cobriria qualquer coisa desenhada na mesma janela.
class CommandBar : Window
{
    readonly BrowserStore store;
    readonly CommandMode mode;
    /// Aba da janela rápida, quando a barra é dela.
    readonly Tab? owner;
    readonly TextBox field;
    readonly StackPanel rows = new() { Margin = new(8) };
    readonly Border line = new() { Height = 1 };
    List<Suggestion> suggestions = [];
    int? highlighted;
    bool isClosing;

    public event Action<string>? Submitted;
    public event Action<Suggestion>? Chosen;
    public event Action? Cancelled;

    public CommandBar(BrowserStore store, Window parent, CommandMode mode, string text = "", Tab? owner = null)
    {
        this.store = store;
        this.mode = mode;
        this.owner = owner;
        Owner = parent;
        Title = "Endereço";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.Height;
        FontSize = 13;

        var area = (FrameworkElement)parent.Content;
        var corner = Native.ScreenPoint(area, new(0, 0));
        // Margem em volta para a sombra.
        Width = Math.Min(660, area.ActualWidth);
        Left = corner.X + (area.ActualWidth - Width) / 2;
        Top = corner.Y + Math.Min(110, area.ActualHeight / 5);

        field = new TextBox
        {
            Text = text,
            FontSize = 17,
            BorderThickness = new(0),
            Background = Brushes.Transparent,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        // Só o contorno da barra: o campo não precisa de outro.
        field.Style = new Style(typeof(TextBox))
        {
            Setters =
            {
                new Setter(ForegroundProperty, new DynamicResourceExtension("TextFillColorPrimaryBrush")),
                new Setter(TextBox.CaretBrushProperty, new DynamicResourceExtension("TextFillColorPrimaryBrush")),
                new Setter(TemplateProperty, PlainField()),
            },
        };
        var hint = Ui.Secondary(mode == CommandMode.History ? "Buscar no histórico" : "Pesquise ou digite um endereço", 17);
        hint.IsHitTestVisible = false;
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.Margin = new(2, 0, 0, 0);
        hint.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        System.Windows.Automation.AutomationProperties.SetName(field, hint.Text);

        var glass = Ui.Icon(mode == CommandMode.History ? "\uE81C" : "\uE721", 15);
        glass.Margin = new(0, 0, 12, 0);
        DockPanel.SetDock(glass, Dock.Left);
        line.SetResourceReference(Border.BackgroundProperty, "DividerStrokeColorDefaultBrush");
        var card = new Border
        {
            Margin = new(20),
            CornerRadius = new(14),
            BorderThickness = new(1),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.3 },
            Child = new StackPanel
            {
                Children =
                {
                    new DockPanel { Height = 52, Margin = new(16, 0, 16, 0), Children = { glass, new Grid { Children = { hint, field } } } },
                    line, rows,
                },
            },
        };
        card.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        Content = card;

        field.TextChanged += (_, _) =>
        {
            hint.Visibility = field.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            highlighted = null;
            Suggest();
        };
        PreviewKeyDown += OnKey;
        Deactivated += (_, _) => Cancel();
        Closing += (_, _) => isClosing = true;
        Loaded += (_, _) =>
        {
            Activate();
            field.Focus();
            field.SelectAll();
            Ui.Appear(card, store.Prefs, fromY: -10);
        };
        // O endereço que vem preenchido não gera sugestões: só o que a pessoa digitar.
        if (mode == CommandMode.History) Suggest();
        else ShowRows();
    }

    static ControlTemplate PlainField()
    {
        var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        host.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        return new ControlTemplate(typeof(TextBox)) { VisualTree = host };
    }

    void Suggest()
    {
        suggestions = store.Suggest(field.Text, mode == CommandMode.History, owner);
        ShowRows();
    }

    void ShowRows()
    {
        rows.Children.Clear();
        line.Visibility = rows.Visibility = suggestions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        for (var i = 0; i < suggestions.Count; i++) rows.Children.Add(Row(suggestions[i], i == highlighted));
    }

    Button Row(Suggestion suggestion, bool isHighlighted)
    {
        var icon = Ui.Icon(suggestion.Tab != null ? "\uE8A0" : "\uE81C", 13);
        icon.Margin = new(0, 0, 10, 0);
        DockPanel.SetDock(icon, Dock.Left);
        var title = new TextBlock
        {
            Text = suggestion.Tab?.Title ?? suggestion.Entry!.Title,
            MaxWidth = 340,
            Margin = new(0, 0, 10, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        DockPanel.SetDock(title, Dock.Left);
        var detail = Ui.Secondary(suggestion.Tab != null ? "Ir para a aba" : suggestion.Entry!.Url);
        detail.TextWrapping = TextWrapping.NoWrap;
        detail.TextTrimming = TextTrimming.CharacterEllipsis;
        detail.VerticalAlignment = VerticalAlignment.Center;
        var row = new Button
        {
            Height = 34,
            Padding = new(10, 0, 10, 0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new DockPanel { Children = { icon, title, detail } },
        };
        row.SetResourceReference(StyleProperty, "PlainButton");
        if (isHighlighted) row.SetResourceReference(BackgroundProperty, "SubtleFillColorSecondaryBrush");
        row.Click += (_, _) => Choose(suggestion);
        return row;
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                Move(1);
                break;
            case Key.Up:
                Move(-1);
                break;
            case Key.Escape:
                Cancel();
                break;
            case Key.Enter:
                if ((highlighted ?? (mode == CommandMode.History ? 0 : null)) is { } index && index < suggestions.Count) Choose(suggestions[index]);
                else
                {
                    var text = field.Text;
                    Finish(() => Submitted?.Invoke(text));
                }
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    void Move(int step)
    {
        if (suggestions.Count == 0) return;
        var next = (highlighted ?? -1) + step;
        highlighted = next < 0 ? null : Math.Min(next, suggestions.Count - 1);
        ShowRows();
    }

    void Choose(Suggestion suggestion) => Finish(() => Chosen?.Invoke(suggestion));

    void Cancel() => Finish(() => Cancelled?.Invoke());

    /// Fechar tira o foco da barra, o que também a cancelaria: só vale o primeiro motivo.
    void Finish(Action action)
    {
        if (isClosing) return;
        isClosing = true;
        Owner?.Activate();
        Close();
        action();
    }
}

/// Abas recentes, mostradas enquanto o Ctrl estiver pressionado (Ctrl+Tab).
class SwitcherWindow : Window
{
    readonly StackPanel cards = new() { Orientation = Orientation.Horizontal };

    public SwitcherWindow(Window parent)
    {
        Owner = parent;
        Title = "Abas recentes";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        // O teclado continua na página: é ela que avisa das teclas.
        ShowActivated = false;
        Focusable = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var card = new Border
        {
            Margin = new(20),
            Padding = new(10),
            CornerRadius = new(16),
            BorderThickness = new(1),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.3 },
            Child = cards,
        };
        card.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        Content = card;
    }

    public void Show(Switcher switcher)
    {
        cards.Children.Clear();
        for (var i = 0; i < switcher.Tabs.Count; i++) cards.Children.Add(Card(switcher.Tabs[i], i == switcher.Index));
        if (!IsVisible) Show();
    }

    /// Prévia da página, ou o ícone enquanto a aba nunca foi vista.
    static Border Card(Tab tab, bool isHighlighted)
    {
        static ContentControl Icon(Tab tab, double size) => new()
        {
            Content = tab,
            ContentTemplate = (DataTemplate)Application.Current.Resources["TabIcon"],
            Width = size,
            Height = size,
            Focusable = false,
        };

        var preview = new Image { Stretch = Stretch.UniformToFill, VerticalAlignment = VerticalAlignment.Top };
        preview.SetBinding(Image.SourceProperty, new Binding(nameof(Tab.Preview)) { Source = tab });
        var picture = new Grid { Height = 100, Clip = new RectangleGeometry(new(0, 0, 154, 100), 8, 8) };
        var back = new Border();
        back.SetResourceReference(Border.BackgroundProperty, "ControlFillColorSecondaryBrush");
        picture.Children.Add(back);
        if (tab.Preview is null) picture.Children.Add(Icon(tab, 32));
        picture.Children.Add(preview);

        var icon = Icon(tab, 14);
        DockPanel.SetDock(icon, Dock.Left);
        var card = new Border
        {
            Width = 170,
            Padding = new(8),
            CornerRadius = new(10),
            Child = new StackPanel
            {
                Children =
                {
                    picture,
                    new DockPanel
                    {
                        Margin = new(0, 8, 0, 0),
                        Children =
                        {
                            icon,
                            new TextBlock { Text = tab.Title, FontSize = 11, Margin = new(6, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis },
                        },
                    },
                },
            },
        };
        if (isHighlighted) card.SetResourceReference(Border.BackgroundProperty, "ControlStrongFillColorDisabledBrush");
        return card;
    }
}
