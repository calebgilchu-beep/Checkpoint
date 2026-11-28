using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;

namespace ListaJuegos.App;

/// <summary>
/// Marco de ventana propio: se quita la barra de título de Windows y la barra superior de la interfaz ocupa su lugar
/// (arrastrar, doble clic, Aero Snap y menú del sistema siguen siendo los de Windows). Los bordes izquierdo, derecho
/// e inferior siguen siendo los del sistema (invisibles en Windows 10/11), así que redimensionar, la sombra y las
/// esquinas redondeadas no cambian. El borde superior se redimensiona desde una franja de la interfaz.
/// </summary>
public partial class MainWindow
{
    private const int WM_NCCALCSIZE = 0x0083, WM_NCLBUTTONDOWN = 0x00A1, WM_SYSCOMMAND = 0x0112;
    private const int HTCAPTION = 2, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14;

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern IntPtr GetSystemMenu(IntPtr hWnd, bool revert);
    [DllImport("user32.dll")] private static extern int TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr hWnd, IntPtr rect);
    [DllImport("user32.dll")] private static extern bool EnableMenuItem(IntPtr menu, uint id, uint enable);
    [DllImport("user32.dll")] private static extern bool SetMenuDefaultItem(IntPtr menu, uint item, uint byPos);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    private IntPtr _hwnd;
    private bool _wasMaximized;   // estado antes de minimizar: es el que se guarda si se cierra minimizada

    private void InitChrome()
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        // La ventana ya se creó con la barra de título: se vuelve a calcular el área cliente con el gancho puesto.
        SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020);   // NOSIZE|NOMOVE|NOZORDER|NOACTIVATE|FRAMECHANGED

        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized) _wasMaximized = WindowState == WindowState.Maximized;
            OnStateForPerf();
            PostWindowState();
        };
        Activated += (_, _) => PostWindowState();
        Deactivated += (_, _) => PostWindowState();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_NCCALCSIZE && wParam != IntPtr.Zero && !_full)
        {
            // Cálculo normal del sistema (deja los bordes de redimensionar) y luego se devuelve el borde superior a su
            // sitio: así desaparece la barra de título. Maximizada, Windows saca el marco fuera de la pantalla; se
            // compensa para que la barra superior no quede cortada.
            var top = Marshal.PtrToStructure<RECT>(lParam).Top;
            DefWindowProc(hwnd, msg, wParam, lParam);
            var r = Marshal.PtrToStructure<RECT>(lParam);
            r.Top = top + (IsZoomed(hwnd) ? FrameThickness(hwnd) : 0);
            Marshal.StructureToPtr(r, lParam, false);
            handled = true;
            return IntPtr.Zero;
        }
        return IntPtr.Zero;
    }

    private static int FrameThickness(IntPtr hwnd)
    {
        try
        {
            var dpi = GetDpiForWindow(hwnd);
            return GetSystemMetricsForDpi(33, dpi) + GetSystemMetricsForDpi(92, dpi);   // SM_CYFRAME + SM_CXPADDEDBORDER
        }
        catch (EntryPointNotFoundException) { return GetSystemMetrics(33) + GetSystemMetrics(92); }
    }

    private static bool LeftButtonDown()
    {
        var vk = GetSystemMetrics(23) != 0 ? 0x02 : 0x01;   // SM_SWAPBUTTON → VK_RBUTTON / VK_LBUTTON
        return (GetAsyncKeyState(vk) & 0x8000) != 0;
    }

    /// <summary>Órdenes de ventana que manda la interfaz (sin respuesta). Devuelve false si no es una de ellas.</summary>
    private bool HandleWindowCommand(string cmd, System.Text.Json.JsonElement root)
    {
        if (!cmd.StartsWith("win.", StringComparison.Ordinal)) return false;
        // Fuera del manejador de WebView2: los bucles modales (mover, redimensionar, menú) no deben ejecutarse dentro.
        Dispatcher.BeginInvoke(() =>
        {
            switch (cmd)
            {
                case "win.drag":
                    if (_full || !LeftButtonDown()) return;
                    ReleaseCapture();
                    SendMessage(_hwnd, WM_NCLBUTTONDOWN, HTCAPTION, IntPtr.Zero);
                    break;
                case "win.resize":
                    if (_full || WindowState != WindowState.Normal || ResizeMode is ResizeMode.NoResize or ResizeMode.CanMinimize || !LeftButtonDown()) return;
                    var edge = root.TryGetProperty("args", out var a) && a.TryGetProperty("edge", out var e) ? e.GetString() : "top";
                    ReleaseCapture();
                    SendMessage(_hwnd, WM_NCLBUTTONDOWN, edge switch { "topleft" => HTTOPLEFT, "topright" => HTTOPRIGHT, _ => HTTOP }, IntPtr.Zero);
                    break;
                case "win.min": WindowState = WindowState.Minimized; break;
                case "win.max":
                    if (_full) SetFullScreen(false);
                    else WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                    break;
                case "win.close": Close(); break;
                case "win.menu": ShowSystemMenu(); break;
                case "win.state": PostWindowState(); break;
            }
        });
        return true;
    }

    private void ShowSystemMenu()
    {
        var menu = GetSystemMenu(_hwnd, false);
        if (menu == IntPtr.Zero || !GetCursorPos(out var p)) return;
        const uint byCmd = 0, enabled = 0, grayed = 1;
        var max = WindowState == WindowState.Maximized || _full;
        EnableMenuItem(menu, 0xF120, byCmd | (max ? enabled : grayed));        // SC_RESTORE
        EnableMenuItem(menu, 0xF010, byCmd | (max ? grayed : enabled));        // SC_MOVE
        EnableMenuItem(menu, 0xF000, byCmd | (max ? grayed : enabled));        // SC_SIZE
        EnableMenuItem(menu, 0xF020, byCmd | enabled);                         // SC_MINIMIZE
        EnableMenuItem(menu, 0xF030, byCmd | (max ? grayed : enabled));        // SC_MAXIMIZE
        EnableMenuItem(menu, 0xF060, byCmd | enabled);                         // SC_CLOSE
        SetMenuDefaultItem(menu, 0xF060, 0);
        var id = TrackPopupMenu(menu, 0x0100 | 0x0002, p.X, p.Y, 0, _hwnd, IntPtr.Zero);   // TPM_RETURNCMD | TPM_RIGHTBUTTON
        if (id != 0) PostMessage(_hwnd, WM_SYSCOMMAND, id, IntPtr.Zero);
    }

    private void PostWindowState()
    {
        if (Web.CoreWebView2 == null) return;
        PostEvent("window", new { max = WindowState == WindowState.Maximized, active = IsActive, full = _full });
    }

    // ───────── consumo: con la ventana minimizada, WebView2 deja de pintar y libera memoria ─────────
    private void OnStateForPerf()
    {
        var core = Web.CoreWebView2;
        if (core == null) return;
        if (WindowState == WindowState.Minimized)
        {
            Web.Visibility = Visibility.Hidden;                                   // IsVisible=false: sin pintar ni animaciones
            core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
        }
        else if (Web.Visibility != Visibility.Visible && Fallback.Visibility != Visibility.Visible)
        {
            core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
            Web.Visibility = Visibility.Visible;
        }
    }
}
