using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace Brisa;

/// Uma notificação enviada por um site, na tela ou esperando a vez.
class SiteNotification
{
    readonly CoreWebView2Notification source;
    bool isShown;

    public Tab Tab { get; }
    /// Quem enviou, dito pelo motor: o título e o texto são do site e podem fingir ser de outro.
    public string Site { get; }
    public string Title { get; }
    public string Body { get; }
    /// O ícone da aba, até chegar a imagem da notificação.
    public ContentControl Icon { get; }

    /// O site a cancelou ou trocou por outra mais nova, ou a página dela fechou.
    public event Action? Withdrawn;

    public SiteNotification(Tab tab, CoreWebView2 core, CoreWebView2NotificationReceivedEventArgs e)
    {
        Tab = tab;
        source = e.Notification;
        Site = Tab.HostOf(e.SenderOrigin) ?? e.SenderOrigin;
        Title = Shorten(source.Title, 120).ReplaceLineEndings(" ");
        Body = Shorten(source.Body, 400).Trim();
        Icon = new()
        {
            Content = tab,
            ContentTemplate = (DataTemplate)Application.Current.Resources["TabIcon"],
            Width = 36,
            Height = 36,
            Focusable = false,
        };
        source.CloseRequested += (_, _) => Withdrawn?.Invoke();
        tab.PropertyChanged += OnTabChanged;
        if (source.IconUri is { Length: > 0 } picture) _ = LoadIcon(core, picture);
    }

    static string Shorten(string text, int length) => text.Length > length ? text[..length] + "…" : text;

    void OnTabChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Tab.View)) Withdrawn?.Invoke();
    }

    async Task LoadIcon(CoreWebView2 core, string url)
    {
        try
        {
            if (Images.Decode(await SiteIcon.Read(core, url)) is not { } image) return;
            Icon.ContentTemplate = null;
            Icon.Content = new Image { Source = image };
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ObjectDisposedException)
        {
            // A página fechou enquanto a imagem vinha.
        }
    }

    // MARK: Respostas ao site

    public void Shown()
    {
        if (isShown) return;
        isShown = true;
        Report(source.ReportShown);
    }

    public void Clicked()
    {
        Tab.NotificationClick = DateTime.UtcNow;
        Report(source.ReportClicked);
    }

    /// Saiu da fila: o site fica sabendo, e ela não acompanha mais a aba.
    public void End(bool tellsSite)
    {
        Tab.PropertyChanged -= OnTabChanged;
        if (!tellsSite) return;
        Shown(); // O motor só aceita o fechamento depois disto.
        Report(source.ReportClosed);
    }

    static void Report(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ObjectDisposedException or ArgumentException)
        {
            // A página já não existe, ou o próprio site fechou a notificação antes.
        }
    }
}

/// O cartão de uma notificação. Um clique abre a aba dela; arrastá-lo para a direita o fecha.
class NotificationCard : Border
{
    public const double CardWidth = 344;
    /// Espaço em volta do cartão para a sombra dele.
    public const double Shadow = 16;
    /// De quanto à esquerda ele vem ao aparecer.
    public const double Entrance = 72;

    readonly ScaleTransform scale = new(1, 1);
    readonly TranslateTransform move = new();
    readonly Preferences prefs;
    /// Onde o mouse desceu, e o quanto o cartão já estava fora do lugar.
    (double Mouse, double Card)? grab;
    bool hasMoved;
    (double X, int Time) last;
    /// Pixels por milissegundo no fim do arrasto.
    double speed;

    public event Action? Opened;
    public event Action? Dismissed;

    public NotificationCard(SiteNotification notification, Preferences prefs)
    {
        this.prefs = prefs;
        Width = CardWidth;
        MinHeight = 76;
        Padding = new(14, 12, 10, 12);
        CornerRadius = new(14);
        BorderThickness = new(1);
        VerticalAlignment = VerticalAlignment.Top;
        Cursor = Cursors.Hand;
        RenderTransformOrigin = new(0.5, 1);
        RenderTransform = new TransformGroup { Children = { scale, move } };
        Effect = new DropShadowEffect { BlurRadius = Shadow, ShadowDepth = 2, Opacity = 0.35 };
        SetResourceReference(BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        SetResourceReference(BorderBrushProperty, "ControlStrokeColorDefaultBrush");

        var title = new TextBlock { Text = notification.Title, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var site = Ui.Secondary(notification.Site, 11);
        site.TextWrapping = TextWrapping.NoWrap;
        site.TextTrimming = TextTrimming.CharacterEllipsis;
        var text = new StackPanel { Margin = new(12, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, Children = { title, site } };
        if (notification.Body.Length > 0)
            text.Children.Add(new TextBlock
            {
                Text = notification.Body,
                Margin = new(0, 3, 0, 0),
                LineHeight = 18,
                MaxHeight = 72,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });

        var close = Ui.IconButton("\uE711", "Fechar", () => Dismissed?.Invoke());
        close.FontSize = 11;
        close.VerticalAlignment = VerticalAlignment.Top;
        notification.Icon.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(notification.Icon, Dock.Left);
        DockPanel.SetDock(close, Dock.Right);
        Child = new DockPanel { Children = { notification.Icon, close, text } };
    }

    // MARK: Animação

    public TimeSpan Time(double milliseconds) => TimeSpan.FromMilliseconds(prefs.Animates ? milliseconds : 0);

    public static void Animate(IAnimatable target, DependencyProperty property, double? from, double to, TimeSpan time,
                               EasingMode mode = EasingMode.EaseOut, Action? done = null)
    {
        var animation = new DoubleAnimation { From = from, To = to, Duration = time, EasingFunction = new CubicEase { EasingMode = mode } };
        if (done != null) animation.Completed += (_, _) => done();
        target.BeginAnimation(property, animation);
    }

    /// Chega da esquerda para a direita.
    public void Enter()
    {
        Animate(move, TranslateTransform.XProperty, -Entrance, 0, Time(380));
        Animate(this, OpacityProperty, 0, 1, Time(260));
    }

    /// Estava atrás da que saiu: cresce até a frente.
    public void Rise()
    {
        Animate(scale, ScaleTransform.ScaleXProperty, 0.93, 1, Time(320));
        Animate(scale, ScaleTransform.ScaleYProperty, 0.93, 1, Time(320));
        Animate(move, TranslateTransform.YProperty, 7, 0, Time(320));
        Animate(this, OpacityProperty, 0, 1, Time(260));
    }

    /// Sai pela direita, de onde estiver. Solto de um arrasto, continua no embalo.
    public void Leave(Action done)
    {
        IsHitTestVisible = false;
        var mode = move.X > 0 ? EasingMode.EaseOut : EasingMode.EaseIn;
        Animate(move, TranslateTransform.XProperty, null, CardWidth + 2 * Shadow, Time(340), mode, done);
        Animate(this, OpacityProperty, null, 0, Time(340), EasingMode.EaseIn);
    }

    // MARK: Arrastar

    double MouseX(MouseEventArgs e) => e.GetPosition(Window.GetWindow(this)).X;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        // Para onde a animação estiver, e o mouse assume dali.
        var x = move.X;
        move.BeginAnimation(TranslateTransform.XProperty, null);
        move.X = x;
        BeginAnimation(OpacityProperty, null);
        grab = (MouseX(e), x);
        hasMoved = false;
        speed = 0;
        last = (MouseX(e), e.Timestamp);
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (grab is not { } start) return;
        var x = MouseX(e);
        hasMoved |= Math.Abs(x - start.Mouse) > SystemParameters.MinimumHorizontalDragDistance;
        if (!hasMoved) return;
        if (e.Timestamp > last.Time) speed = (x - last.X) / (e.Timestamp - last.Time);
        last = (x, e.Timestamp);
        var distance = start.Card + x - start.Mouse;
        // Para a esquerda não há saída: o cartão resiste.
        move.X = distance > 0 ? distance : Math.Max(-Entrance / 2, distance * 0.2);
        Opacity = 1 - 0.5 * Math.Clamp(distance / CardWidth, 0, 1);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (grab is null) return;
        grab = null;
        // Parado antes de soltar, o embalo já passou.
        if (e.Timestamp - last.Time > 80) speed = 0;
        var isOut = hasMoved && (move.X > CardWidth * 0.3 || (move.X > 12 && speed > 0.6));
        ReleaseMouseCapture();
        e.Handled = true;
        if (!hasMoved) Opened?.Invoke();
        else if (isOut) Dismissed?.Invoke();
        else Return();
    }

    /// Outra janela tomou o mouse no meio do arrasto.
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (grab is null) return;
        grab = null;
        Return();
    }

    void Return()
    {
        Animate(move, TranslateTransform.XProperty, null, 0, Time(260));
        Animate(this, OpacityProperty, null, 1, Time(260));
    }
}

/// As notificações dos sites no canto superior direito da tela, como no Mac. Só a da frente conta o tempo:
/// as outras esperam atrás dela, para a pessoa conseguir ler uma de cada vez.
/// É uma janela própria, sem dona, para aparecer mesmo com o Brisa minimizado ou atrás de outro programa.
class NotificationWindow : Window
{
    static NotificationWindow? current;

    readonly Preferences prefs;
    /// A primeira é a da frente.
    readonly List<SiteNotification> queue = [];
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(6) };
    readonly Grid front = new() { VerticalAlignment = VerticalAlignment.Top };
    /// Os cartões que estão saindo: aqui, não ocupam espaço nem empurram o da frente.
    readonly Canvas leaving = new();
    readonly Border near = Plate(12, 7), far = Plate(24, 14);
    readonly Button clear = new();
    readonly StackPanel column = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
    /// Leva o que está atrás e embaixo do cartão da frente quando ele chega ou muda de altura.
    readonly TranslateTransform below = new();
    NotificationCard? card;

    public static void Add(SiteNotification notification, Preferences prefs) => (current ??= new(prefs)).Enqueue(notification);

    NotificationWindow(Preferences prefs)
    {
        this.prefs = prefs;
        Title = "Notificações do Brisa";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        // As partes transparentes deixam o clique passar para o que está embaixo.
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        FontSize = 13;
        UseLayoutRounding = true;
        Width = NotificationCard.Entrance + NotificationCard.CardWidth + 2 * NotificationCard.Shadow;
        Height = 260;

        clear.SetResourceReference(StyleProperty, "PlainButton");
        clear.SetResourceReference(BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        clear.FontSize = 12;
        clear.Padding = new(12, 5, 12, 6);
        clear.Margin = new(0, 24, 0, 0);
        clear.HorizontalAlignment = HorizontalAlignment.Right;
        clear.Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 1, Opacity = 0.3 };
        clear.Opacity = 0;
        clear.IsHitTestVisible = false;
        clear.Click += (_, _) => Clear();
        near.RenderTransform = far.RenderTransform = clear.RenderTransform = below;

        column.Margin = new(0, NotificationCard.Shadow, NotificationCard.Shadow, 0);
        column.Width = NotificationCard.CardWidth;
        column.Children.Add(new Grid { Children = { far, near, front, leaving } });
        column.Children.Add(clear);
        Content = column;

        // Com o mouse em cima, a pessoa está lendo ou arrastando: o tempo recomeça quando ele sai.
        column.MouseEnter += (_, _) => timer.Stop();
        column.MouseLeave += (_, _) => RestartTimer();
        timer.Tick += (_, _) => Dismiss(queue[0]);
        SourceInitialized += (_, _) => Native.KeepInactive(this);
        Closed += (_, _) =>
        {
            timer.Stop();
            foreach (var notification in queue) notification.End(tellsSite: false);
            if (current == this) current = null;
        };
    }

    /// Borda de um cartão que espera atrás do da frente.
    static Border Plate(double inset, double drop)
    {
        var plate = new Border
        {
            Height = 40,
            Margin = new(inset, 0, inset, -drop),
            VerticalAlignment = VerticalAlignment.Bottom,
            CornerRadius = new(14),
            BorderThickness = new(1),
            Opacity = 0,
            IsHitTestVisible = false,
            Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 1, Opacity = 0.25 },
        };
        plate.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        plate.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        return plate;
    }

    // MARK: Fila

    void Enqueue(SiteNotification notification)
    {
        notification.Withdrawn += () => Remove(notification, tellsSite: false);
        queue.Add(notification);
        if (queue.Count == 1)
        {
            Place();
            Show();
            Present(c => c.Enter());
            // Chegando várias juntas, as de trás vêm com a da frente.
            NotificationCard.Animate(below, TranslateTransform.XProperty, -NotificationCard.Entrance, 0, card!.Time(380));
        }
        ShowWaiting();
    }

    /// O canto do monitor em que está a janela do Brisa usada por último.
    void Place()
    {
        if (Application.Current.MainWindow is not { } main) return;
        var area = Native.WorkArea(main);
        (Left, Top) = (area.Right - Width, area.Top);
    }

    void Dismiss(SiteNotification notification) => Remove(notification, tellsSite: true);

    void Remove(SiteNotification notification, bool tellsSite)
    {
        var index = queue.IndexOf(notification);
        if (index < 0) return;
        queue.RemoveAt(index);
        notification.End(tellsSite);
        if (index == 0) Advance();
        ShowWaiting();
    }

    void Clear()
    {
        var all = queue.ToList();
        queue.Clear();
        foreach (var notification in all) notification.End(tellsSite: true);
        Advance();
        ShowWaiting();
    }

    void Open(SiteNotification notification)
    {
        notification.Clicked();
        Dismiss(notification);
        notification.Tab.Owner?.Reveal(notification.Tab);
    }

    // MARK: Na tela

    /// A da frente sai, e a seguinte toma o lugar dela.
    void Advance()
    {
        timer.Stop();
        if (card is { } old)
        {
            card = null;
            var height = front.ActualHeight;
            front.Children.Remove(old);
            leaving.Children.Add(old);
            old.Leave(() =>
            {
                leaving.Children.Remove(old);
                if (queue.Count == 0 && leaving.Children.Count == 0) Close();
            });
            // Sem outra, o que está embaixo some sem subir.
            if (queue.Count == 0) front.MinHeight = height;
        }
        if (queue.Count > 0) Present(c => c.Rise());
    }

    void Present(Action<NotificationCard> arrive)
    {
        var notification = queue[0];
        var before = front.ActualHeight;
        front.MinHeight = 0;
        front.Children.Clear();
        card = new NotificationCard(notification, prefs);
        card.Opened += () => Open(notification);
        card.Dismissed += () => Dismiss(notification);
        front.Children.Add(card);
        front.UpdateLayout();
        if (before > 0) NotificationCard.Animate(below, TranslateTransform.YProperty, before - card.ActualHeight, 0, card.Time(320));
        arrive(card);
        notification.Shown();
        RestartTimer();
    }

    /// Os cartões de trás e o botão, conforme quantas esperam.
    void ShowWaiting()
    {
        Fade(near, queue.Count > 1);
        Fade(far, queue.Count > 2);
        Fade(clear, queue.Count > 1);
        clear.IsHitTestVisible = queue.Count > 1;
        // Ao sumir, o botão mantém o que dizia.
        if (queue.Count > 1) clear.Content = $"Limpar tudo ({queue.Count})";
    }

    void Fade(UIElement element, bool isVisible) =>
        NotificationCard.Animate(element, OpacityProperty, null, isVisible ? 1 : 0, TimeSpan.FromMilliseconds(prefs.Animates ? 220 : 0));

    void RestartTimer()
    {
        timer.Stop();
        if (queue.Count > 0 && !column.IsMouseOver) timer.Start();
    }
}
