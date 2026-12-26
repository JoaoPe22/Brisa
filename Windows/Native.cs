using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

// As DLLs abaixo são do Windows: sem isto, uma com o mesmo nome ao lado do Brisa.exe entraria no lugar.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace Brisa;

/// O pouco do Windows que o WPF não oferece.
static class Native
{
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern short GetKeyState(int key);
    [DllImport("user32.dll")] static extern uint MapVirtualKeyW(uint code, uint type);
    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr window, IntPtr region, bool redraw);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int process);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Pixel point);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Pixel point);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, uint kind);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Pixel point, uint fallback);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr window, uint fallback);
    [DllImport("user32.dll")] static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] static extern int GetWindowLongW(IntPtr window, int index);
    [DllImport("user32.dll")] static extern int SetWindowLongW(IntPtr window, int index, int value);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    static extern int AssocQueryStringW(int flags, int kind, string association, string? extra, StringBuilder? text, ref uint size);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHGetKnownFolderPath(in Guid folder, uint flags, IntPtr user, out string? path);

    [StructLayout(LayoutKind.Sequential)]
    struct Pixel
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo
    {
        public int Size, Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom, Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, FreePhysical, TotalPage, FreePage, TotalVirtual, FreeVirtual, FreeExtended;
    }

    /// A tecla estava apertada quando chegou o evento que está sendo tratado. Em um toque rápido,
    /// ela já pode ter sido solta agora.
    public static bool WasDown(Key key) => GetKeyState(KeyInterop.VirtualKeyFromKey(key)) < 0;

    /// Lê o teclado de verdade: com o foco na página, o WPF pode não saber das teclas.
    public static bool IsDown(Key key) => GetAsyncKeyState(KeyInterop.VirtualKeyFromKey(key)) < 0;

    public static bool IsControlDown => IsDown(Key.LeftCtrl) || IsDown(Key.RightCtrl);
    public static bool IsShiftDown => IsDown(Key.LeftShift) || IsDown(Key.RightShift);
    /// Só o Alt da esquerda: Ctrl+Alt com o da direita é o AltGr de teclados como o ABNT2.
    public static bool IsAltDown => IsDown(Key.LeftAlt);

    public static bool IsMouseDown => GetAsyncKeyState(1) < 0;

    /// O caractere impresso na tecla, no teclado da pessoa: "[" fica em teclas diferentes no ABNT2 e no americano.
    public static char CharOf(Key key) =>
        (char)(MapVirtualKeyW((uint)KeyInterop.VirtualKeyFromKey(key), 2) & 0xFFFF);

    /// Arredonda os cantos de uma página: ela é uma janela própria, que o WPF não consegue recortar.
    public static void Round(HwndHost view, double radius)
    {
        if (view.Handle == IntPtr.Zero) return;
        if (radius <= 0)
        {
            SetWindowRgn(view.Handle, IntPtr.Zero, true);
            return;
        }
        var scale = VisualTreeHelper.GetDpi(view);
        var size = (int)(radius * 2 * scale.DpiScaleX);
        // O Windows fica dono da região e a apaga quando chega outra.
        SetWindowRgn(view.Handle, CreateRoundRectRgn(
            0, 0, (int)Math.Ceiling(view.ActualWidth * scale.DpiScaleX) + 1,
            (int)Math.Ceiling(view.ActualHeight * scale.DpiScaleY) + 1, size, size), true);
    }

    /// Deixa o Brisa já aberto vir para a frente quando outro o chama.
    public static void AllowForeground() => AllowSetForegroundWindow(-1);

    public static bool IsMemoryLow
    {
        get
        {
            var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            return GlobalMemoryStatusEx(ref status) && status.Load >= 90;
        }
    }

    /// Nome do app que abre links "mailto:", "tel:"…; null se nenhum abre.
    public static string? AppFor(string scheme)
    {
        const int friendlyAppName = 4, isProtocol = 0x1000;
        uint size = 0;
        AssocQueryStringW(isProtocol, friendlyAppName, scheme, null, null, ref size);
        if (size == 0) return null;
        var name = new StringBuilder((int)size);
        return AssocQueryStringW(isProtocol, friendlyAppName, scheme, null, name, ref size) == 0 ? name.ToString() : null;
    }

    /// O Brisa.exe está na pasta em que os sites salvam arquivos?
    public static bool RunsFromDownloads
    {
        get
        {
            var downloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            return SHGetKnownFolderPath(downloads, 0, IntPtr.Zero, out var path) == 0 && path != null
                && Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)
                    .Equals(Path.TrimEndingDirectorySeparator(path), StringComparison.OrdinalIgnoreCase);
        }
    }

    /// Onde o mouse está, mesmo sobre uma página, que o WPF não enxerga.
    public static Point CursorIn(Visual element) =>
        GetCursorPos(out var pixel) && PresentationSource.FromVisual(element) != null
            ? element.PointFromScreen(new(pixel.X, pixel.Y))
            : new(-100, -100);

    /// Janela do Brisa embaixo do mouse, ou zero se ali há outro programa ou a área de trabalho.
    public static IntPtr OwnWindowUnderCursor
    {
        get
        {
            const uint root = 2;
            if (!GetCursorPos(out var pixel)) return IntPtr.Zero;
            var window = GetAncestor(WindowFromPoint(pixel), root);
            GetWindowThreadProcessId(window, out var process);
            return process == Environment.ProcessId ? window : IntPtr.Zero;
        }
    }

    /// Lugar para uma janela deste tamanho, com a barra de título embaixo do mouse e inteira no monitor dele.
    public static Rect PlaceAtCursor(Visual element, Size size)
    {
        const uint nearest = 2;
        GetCursorPos(out var pixel);
        var mouse = ScaleOf(element).Transform(new Point(pixel.X, pixel.Y));
        var area = WorkArea(MonitorFromPoint(pixel, nearest), element);
        var (width, height) = (Math.Min(size.Width, area.Width), Math.Min(size.Height, area.Height));
        return new(Math.Clamp(mouse.X - 120, area.Left, area.Right - width), Math.Clamp(mouse.Y - 16, area.Top, area.Bottom - height), width, height);
    }

    /// O monitor da janela, sem a barra de tarefas. Minimizada, vale o monitor em que ela estava.
    public static Rect WorkArea(Window window)
    {
        const uint nearest = 2;
        return WorkArea(MonitorFromWindow(new WindowInteropHelper(window).Handle, nearest), window);
    }

    static Rect WorkArea(IntPtr monitor, Visual element)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfoW(monitor, ref info);
        var scale = ScaleOf(element);
        return new(scale.Transform(new Point(info.WorkLeft, info.WorkTop)), scale.Transform(new Point(info.WorkRight, info.WorkBottom)));
    }

    static Matrix ScaleOf(Visual element) => PresentationSource.FromVisual(element)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;

    /// A janela só mostra: não recebe o mouse nem o teclado, e não entra no Alt+Tab.
    public static void LetMouseThrough(Window window)
    {
        const int transparent = 0x20;
        AddStyle(window, transparent);
        KeepInactive(window);
    }

    /// A janela recebe o mouse, mas não tira o teclado de onde ele está nem entra no Alt+Tab.
    public static void KeepInactive(Window window)
    {
        const int toolWindow = 0x80, noActivate = 0x8000000;
        AddStyle(window, toolWindow | noActivate);
    }

    static void AddStyle(Window window, int style)
    {
        const int extendedStyle = -20;
        var handle = new WindowInteropHelper(window).Handle;
        SetWindowLongW(handle, extendedStyle, GetWindowLongW(handle, extendedStyle) | style);
    }

    /// Leva a janela para o mouse, que fica a esta distância do canto dela.
    public static void MoveToCursor(Window window, Vector grab)
    {
        const uint noSize = 0x1, noOrder = 0x4, noActivate = 0x10;
        if (!GetCursorPos(out var pixel)) return;
        var scale = VisualTreeHelper.GetDpi(window);
        SetWindowPos(new WindowInteropHelper(window).Handle, IntPtr.Zero, (int)(pixel.X - grab.X * scale.DpiScaleX),
            (int)(pixel.Y - grab.Y * scale.DpiScaleY), 0, 0, noSize | noOrder | noActivate);
    }

    /// Volta a janela ao lugar salvo, se ele ainda estiver em algum monitor.
    public static bool Restore(Window window, double[]? bounds)
    {
        if (bounds is not [var left, var top, var width, var height] || !bounds.All(double.IsFinite) || width < 200 || height < 200) return false;
        var screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        // A barra de título precisa continuar ao alcance do mouse.
        if (!screens.Contains(new Point(left + width / 2, top + 10))) return false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        (window.Left, window.Top, window.Width, window.Height) = (left, top, width, height);
        return true;
    }

    /// Canto da janela na tela, nas medidas do WPF.
    public static Point ScreenPoint(Visual element, Point point)
    {
        var target = PresentationSource.FromVisual(element)?.CompositionTarget;
        var screen = element.PointToScreen(point);
        return target?.TransformFromDevice.Transform(screen) ?? screen;
    }
}
