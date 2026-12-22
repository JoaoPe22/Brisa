using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Brisa;

/// Peças de interface usadas em mais de um lugar.
static class Ui
{
    /// Menus abertos: enquanto houver um, as abas reveladas no modo foco não se escondem.
    public static int OpenMenus { get; private set; }
    static ContextMenu? openMenu;

    public static FontFamily Icons => (FontFamily)Application.Current.Resources["Icons"];

    public static TextBlock Icon(string symbol, double size = 14) =>
        new() { Text = symbol, FontFamily = Icons, FontSize = size, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };

    public static TextBlock Secondary(string text, double size = 12)
    {
        var block = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        return block;
    }

    public static Button IconButton(string symbol, string help, Action action)
    {
        var button = new Button { Content = symbol, ToolTip = help };
        button.SetResourceReference(FrameworkElement.StyleProperty, "IconButton");
        System.Windows.Automation.AutomationProperties.SetName(button, help);
        button.Click += (_, _) => action();
        return button;
    }

    /// Ícone colorido que representa um perfil.
    public static Border Badge(Space space, double size) => new()
    {
        Width = size,
        Height = size,
        CornerRadius = new(size * 0.3),
        Background = space.Brush,
        Child = new TextBlock
        {
            Text = space.Symbol,
            FontFamily = Icons,
            FontSize = size * 0.5,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        },
    };

    public static Color Alpha(Color color, double opacity) => Color.FromArgb((byte)(255 * opacity), color.R, color.G, color.B);

    // MARK: Menus

    public static MenuItem Item(string title, Action action, string? keys = null, bool isEnabled = true, object? icon = null)
    {
        // Um "_" no nome de um perfil viraria sublinhado de atalho.
        var item = new MenuItem { Header = title.Replace("_", "__"), IsEnabled = isEnabled, InputGestureText = keys ?? "", Icon = icon };
        item.Click += (_, _) => action();
        return item;
    }

    public static void Open(ContextMenu menu, UIElement anchor, PlacementMode placement = PlacementMode.Bottom)
    {
        menu.PlacementTarget = anchor;
        menu.Placement = placement;
        Watch(menu);
        menu.IsOpen = true;
    }

    public static void Watch(ContextMenu menu)
    {
        menu.Opened += (_, _) =>
        {
            OpenMenus++;
            openMenu = menu;
        };
        menu.Closed += (_, _) =>
        {
            OpenMenus = Math.Max(0, OpenMenus - 1);
            if (openMenu == menu) openMenu = null;
        };
    }

    /// A página é uma janela à parte: o clique nela não fecha os menus do WPF sozinho.
    public static void CloseMenu()
    {
        if (openMenu != null) openMenu.IsOpen = false;
    }

    // MARK: Animação

    /// Aparece com um leve deslize, se as animações estiverem ligadas.
    public static void Appear(FrameworkElement element, Preferences prefs, double fromX = 0, double fromY = 0)
    {
        if (!prefs.Animates) return;
        var time = new Duration(TimeSpan.FromMilliseconds(180));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var move = new TranslateTransform();
        element.RenderTransform = move;
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, time) { EasingFunction = ease });
        move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(fromX, 0, time) { EasingFunction = ease });
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, 0, time) { EasingFunction = ease });
    }
}
