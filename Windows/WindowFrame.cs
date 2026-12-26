using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;

namespace Brisa;

/// Minimizar, maximizar e fechar, desenhados pelo Brisa na linha do endereço.
class WindowButtons : StackPanel
{
    public const double TotalWidth = 138;

    readonly Button maximize;
    Window? window;

    public WindowButtons()
    {
        Orientation = Orientation.Horizontal;
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Top;
        Height = WindowFrame.Height;
        Add("\uE921", "Minimizar", () => SystemCommands.MinimizeWindow(window!));
        maximize = Add("\uE922", "Maximizar", ToggleMaximized);
        Add("\uE8BB", "Fechar", () => window!.Close()).Tag = "close";
    }

    Button Add(string symbol, string name, Action action)
    {
        var button = new Button { Content = symbol, Width = TotalWidth / 3 };
        button.SetResourceReference(StyleProperty, "WindowButton");
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => action();
        Children.Add(button);
        return button;
    }

    public void Attach(Window owner)
    {
        window = owner;
        owner.StateChanged += (_, _) => ShowState();
        owner.Activated += (_, _) => Opacity = 1;
        owner.Deactivated += (_, _) => Opacity = 0.6;
        ShowState();
    }

    void ShowState()
    {
        var isMaximized = window!.WindowState == WindowState.Maximized;
        maximize.Content = isMaximized ? "\uE923" : "\uE922";
        AutomationProperties.SetName(maximize, isMaximized ? "Restaurar" : "Maximizar");
    }

    public void ToggleMaximized()
    {
        if (window!.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(window);
        else SystemCommands.MaximizeWindow(window);
    }

    /// O botão de maximizar pertence ao Windows, que mostra nele os modelos de encaixe: o WPF não vê o mouse ali.
    public bool IsOverMaximize(Point screen) =>
        IsVisible && new Rect(maximize.RenderSize).Contains(maximize.PointFromScreen(screen));

    public bool IsMaximizeHot { set => maximize.Tag = value ? "hot" : null; }
}

/// Janela sem barra de título: a página ganha o espaço dela. A borda continua a do Windows, com sombra, cantos,
/// encaixe e redimensionamento; só a parte de cima passa a ser desenhada pelo Brisa.
class WindowFrame
{
    /// Altura da linha do endereço, onde a janela também pode ser arrastada pelos espaços vazios.
    public const double Height = 42;

    readonly Window window;
    readonly WindowButtons buttons;
    bool isMaximizePressed;

    public WindowFrame(Window window, WindowButtons buttons)
    {
        this.window = window;
        this.buttons = buttons;
        buttons.Attach(window);
        window.SourceInitialized += (_, _) =>
        {
            const uint noSize = 0x1, noMove = 0x2, noOrder = 0x4, noActivate = 0x10, frameChanged = 0x20;
            var source = (HwndSource)PresentationSource.FromVisual(window)!;
            source.AddHook(OnMessage);
            SetWindowPos(source.Handle, IntPtr.Zero, 0, 0, 0, 0, noSize | noMove | noOrder | noActivate | frameChanged);
        };
    }

    IntPtr OnMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int calculateSize = 0x83, hitTest = 0x84, frameMove = 0xA0, frameDown = 0xA1, frameUp = 0xA2, frameDoubleClick = 0xA3, frameLeave = 0x2A2;
        const int onMaximize = 9;
        // Na tela cheia, a janela não tem moldura nenhuma.
        if (window.WindowStyle == WindowStyle.None) return IntPtr.Zero;
        switch (message)
        {
            case calculateSize when wParam != IntPtr.Zero:
                // O Windows calcula a moldura toda; a parte de cima volta a ser da janela.
                var top = Marshal.ReadInt32(lParam, sizeof(int));
                DefWindowProcW(handle, message, wParam, lParam);
                // Maximizada, a janela passa um pouco da borda do monitor.
                Marshal.WriteInt32(lParam, sizeof(int), top + (IsZoomed(handle) ? BorderOf(handle) : 0));
                handled = true;
                return IntPtr.Zero;
            case hitTest:
                handled = true;
                return HitTest(handle, message, wParam, lParam);
            case frameMove:
                buttons.IsMaximizeHot = wParam == onMaximize;
                if (wParam == onMaximize)
                {
                    const uint leave = 0x2, nonClient = 0x10;
                    var track = new TrackRequest { Size = Marshal.SizeOf<TrackRequest>(), Flags = leave | nonClient, Window = handle };
                    TrackMouseEvent(ref track);
                }
                break;
            case frameLeave:
                buttons.IsMaximizeHot = isMaximizePressed = false;
                break;
            case frameDown or frameDoubleClick when wParam == onMaximize:
                // Sem isto, o Windows desenharia ali o botão antigo dele.
                handled = isMaximizePressed = true;
                break;
            case frameUp when wParam == onMaximize:
                handled = true;
                if (isMaximizePressed) buttons.ToggleMaximized();
                buttons.IsMaximizeHot = isMaximizePressed = false;
                break;
        }
        return IntPtr.Zero;
    }

    /// O que há embaixo do mouse: a borda, o botão de maximizar, um espaço para arrastar a janela ou o conteúdo.
    IntPtr HitTest(IntPtr handle, int message, IntPtr wParam, IntPtr lParam)
    {
        const int content = 1, caption = 2, maximize = 9, topEdge = 12;
        var hit = DefWindowProcW(handle, message, wParam, lParam);
        if (hit != content || window.Content is not FrameworkElement { IsLoaded: true } root) return hit;

        var packed = lParam.ToInt64();
        var screen = new Point((short)(packed & 0xFFFF), (short)(packed >> 16 & 0xFFFF));
        GetWindowRect(handle, out var bounds);
        if (!IsZoomed(handle) && screen.Y < bounds.Top + BorderOf(handle) / 2) return topEdge;
        if (buttons.IsOverMaximize(screen)) return maximize;
        var point = root.PointFromScreen(screen);
        return point.Y < Height && IsEmpty(root, point) ? caption : content;
    }

    static bool IsEmpty(FrameworkElement root, Point point)
    {
        for (var item = root.InputHitTest(point) as DependencyObject; item != null && item != root;
             item = item is Visual ? VisualTreeHelper.GetParent(item) : LogicalTreeHelper.GetParent(item))
            if (item is ButtonBase or TextBoxBase or Thumb or TabView) return false;
        return true;
    }

    static int BorderOf(IntPtr handle)
    {
        const int frame = 33, padding = 92;
        var dpi = GetDpiForWindow(handle);
        return GetSystemMetricsForDpi(frame, dpi) + GetSystemMetricsForDpi(padding, dpi);
    }

    /// Arrasta a janela por um lugar que também recebe cliques, como o endereço. Maximizada, ela volta ao normal no caminho.
    public static void Drag(Window window)
    {
        const int frameDown = 0xA1, caption = 2;
        ReleaseCapture();
        SendMessageW(new WindowInteropHelper(window).Handle, frameDown, caption, IntPtr.Zero);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Bounds
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct TrackRequest
    {
        public int Size;
        public uint Flags;
        public IntPtr Window;
        public uint HoverTime;
    }

    [DllImport("user32.dll")] static extern IntPtr DefWindowProcW(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern IntPtr SendMessageW(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Bounds bounds);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr window);
    [DllImport("user32.dll")] static extern bool TrackMouseEvent(ref TrackRequest request);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] static extern int GetSystemMetricsForDpi(int index, uint dpi);
}
