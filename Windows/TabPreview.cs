using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace Brisa;

/// Retrato da página de uma aba: ao segurar o clique nela, ou junto do mouse enquanto ela é arrastada.
/// É uma janela própria porque a página cobriria qualquer coisa desenhada na mesma janela. O mouse a atravessa.
class TabPreview : Window
{
    /// Espaço em volta do cartão para a sombra dele.
    const double Shadow = 16;
    static TabPreview? current;

    readonly Tab tab;
    readonly Border picture;
    /// Distância entre o mouse e o canto da janela, enquanto ela o segue.
    Vector grab;

    TabPreview(TabView view, Tab tab, double width, double height)
    {
        this.tab = tab;
        Owner = GetWindow(view);
        Title = "Prévia da aba";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        // Arrastada para fora, a aba passa por cima de outros programas.
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        FontSize = 13;
        UseLayoutRounding = true;

        picture = new Border { Width = width, Height = height, CornerRadius = new(8) };
        ShowPicture();
        tab.PropertyChanged += OnTabChanged;
        SourceInitialized += (_, _) => Native.LetMouseThrough(this);
        Closed += (_, _) =>
        {
            tab.PropertyChanged -= OnTabChanged;
            CompositionTarget.Rendering -= FollowMouse;
        };
    }

    void OnTabChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Tab.Preview)) ShowPicture();
    }

    void ShowPicture()
    {
        if (tab.Preview is { } image)
        {
            var brush = new ImageBrush(image) { Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top };
            RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
            picture.Background = brush;
            picture.Child = null;
            return;
        }
        picture.SetResourceReference(Border.BackgroundProperty, "ControlFillColorSecondaryBrush");
        picture.Child = new ContentControl
        {
            Content = tab,
            ContentTemplate = (DataTemplate)Application.Current.Resources["TabIcon"],
            Width = 32,
            Height = 32,
            Focusable = false,
        };
    }

    static Border Card(UIElement child, double padding)
    {
        var card = new Border
        {
            Margin = new(Shadow),
            Padding = new(padding),
            CornerRadius = new(8 + padding),
            BorderThickness = new(1),
            HorizontalAlignment = HorizontalAlignment.Left,
            Effect = new DropShadowEffect { BlurRadius = Shadow, ShadowDepth = 2, Opacity = 0.35 },
            Child = child,
        };
        card.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        return card;
    }

    /// Segurar o clique: a página em tamanho maior ao lado da aba, com o título e o site.
    public static void Hold(TabView view, Tab tab, BrowserStore store)
    {
        Dismiss();
        store.RefreshPreview(tab);
        const double width = 304, height = 190;
        var window = current = new TabPreview(view, tab, width, height);
        var title = new TextBlock
        {
            Text = tab.Title,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new(2, 8, 2, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var site = Ui.Secondary(tab.Preview is null && !tab.IsSelected ? "Abra a aba uma vez para ver a prévia dela" : tab.Host ?? "", 11);
        site.Margin = new(2, 0, 2, 2);
        site.TextWrapping = TextWrapping.NoWrap;
        site.TextTrimming = TextTrimming.CharacterEllipsis;
        var card = Card(new StackPanel { Width = width, Children = { window.picture, title, site } }, 8);
        window.Content = card;

        var isSidebar = store.Prefs.TabLayout == TabLayout.Sidebar;
        var corner = Native.ScreenPoint(view, isSidebar ? new(view.ActualWidth, 0) : new(0, view.ActualHeight));
        var (left, top) = isSidebar ? (corner.X + 14, corner.Y) : (corner.X, corner.Y + 8);
        // A aba pode estar no fim da janela: a prévia recua para caber nela.
        if (window.Owner?.Content is FrameworkElement area)
        {
            const double textHeight = 60, padding = 18;
            var end = Native.ScreenPoint(area, new(area.ActualWidth, area.ActualHeight));
            left = Math.Min(left, end.X - width - padding - 8);
            top = Math.Min(top, end.Y - height - textHeight - padding);
        }
        (window.Left, window.Top) = (left - Shadow, top - Shadow);
        window.Show();
        Ui.Appear(card, store.Prefs, fromX: isSidebar ? -10 : 0, fromY: isSidebar ? 0 : -10);
    }

    /// Arrastar: a aba e um retrato pequeno da página seguem o mouse.
    public static void Follow(TabView view, Tab tab, BrowserStore store, Vector grab)
    {
        Dismiss();
        var window = current = new TabPreview(view, tab, 160, 100) { grab = grab + new Vector(Shadow, Shadow) };
        var stack = new StackPanel { Children = { Card(view.Copy(), 0) } };
        if (tab.Preview != null)
        {
            var small = Card(window.picture, 0);
            small.Margin = new(grab.X + 14 + Shadow, 6 - 2 * Shadow, Shadow, Shadow);
            stack.Children.Add(small);
            Ui.Appear(small, store.Prefs, fromY: -10);
        }
        window.Content = stack;
        var corner = Native.ScreenPoint(view, new(0, 0));
        (window.Left, window.Top) = (corner.X - Shadow, corner.Y - Shadow);
        window.Show();
        // Só enquanto a aba está no ar: parado, o Brisa não desenha nada.
        CompositionTarget.Rendering += window.FollowMouse;
    }

    void FollowMouse(object? sender, EventArgs e) => Native.MoveToCursor(this, grab);

    /// Some de uma vez quando a aba pousa, ou aos poucos quando a pessoa solta o clique.
    public static void Dismiss(bool fades = false)
    {
        if (current is not { } window) return;
        current = null;
        if (!fades)
        {
            window.Close();
            return;
        }
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(120));
        fade.Completed += (_, _) => window.Close();
        window.BeginAnimation(OpacityProperty, fade);
    }
}
