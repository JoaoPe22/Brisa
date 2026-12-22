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
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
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

    /// Barra de título na cor da janela. O Windows 10 ignora o pedido.
    public static void SetTitleBarColor(Window window, Color color)
    {
        const int captionColor = 35;
        var value = color.R | color.G << 8 | color.B << 16;
        if (new WindowInteropHelper(window).Handle is var handle && handle != IntPtr.Zero)
            DwmSetWindowAttribute(handle, captionColor, ref value, sizeof(int));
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
