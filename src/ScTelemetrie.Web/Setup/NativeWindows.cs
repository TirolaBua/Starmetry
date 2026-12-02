using System.Runtime.InteropServices.ComTypes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace ScTelemetrie.Web.Setup;

/// <summary>
/// Console window on/off. The exe is a console application (WinExe would leave out the Blazor files on publish).
/// The background process starts without a window; the launcher behind the shortcut releases its window right away.
/// </summary>
internal static class NativeConsole
{
    private const int AttachParentProcess = -1;

    public static void Show()
    {
        if (!OperatingSystem.IsWindows()) return;
        // started from a command prompt → write there, otherwise an own window
        if (!AttachConsole(AttachParentProcess)) AllocConsole();
    }

    /// <summary>Closes the own console window (launcher behind the shortcut).</summary>
    public static void Hide()
    {
        if (OperatingSystem.IsWindows()) FreeConsole();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AllocConsole();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FreeConsole();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int processId);
}

/// <summary>Windows shortcut (.lnk) via the shell interface IShellLinkW.</summary>
[SupportedOSPlatform("windows")]
internal static class Shortcut
{
    public static void Create(string lnkPath, string target, string workingDir, string description, string iconPath)
    {
        var link = (IShellLinkW)new ShellLink();
        link.SetPath(target);
        link.SetWorkingDirectory(workingDir);
        link.SetDescription(description);
        link.SetIconLocation(iconPath, 0);
        link.SetShowCmd(7); // SW_SHOWMINNOACTIVE: the short launcher window only appears minimised
        ((IPersistFile)link).Save(lnkPath, true);
        Marshal.FinalReleaseComObject(link);
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, int fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(IntPtr hwnd, int fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}

/// <summary>
/// Short splash screen, so that it is clear that Starmetry is running.
/// Plain Win32 (no WinForms/WPF, the app stays net10.0 without -windows). Own thread with a message loop;
/// <see cref="SetStatus"/> and <see cref="Dispose"/> may be called from any thread.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class Splash : IDisposable
{
    private const string ClassName = "StarmetrySplash";
    private static readonly WndProc Proc = WindowProc; // keep the delegate alive, otherwise the GC collects it
    private static Splash? _current;

    private readonly Thread _thread;
    private readonly ManualResetEventSlim _created = new();
    private IntPtr _hwnd;
    private volatile string _status;
    private volatile bool _ok;
    private float _scale = 1f;

    private Splash(string status)
    {
        _status = status;
        _thread = new Thread(Run) { IsBackground = true, Name = "Splash" };
        _thread.SetApartmentState(ApartmentState.STA);
    }

    /// <summary>Shows the splash screen; null if that is not possible (then we go without).</summary>
    public static Splash? Show(string status)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var s = new Splash(status);
            s._thread.Start();
            s._created.Wait(TimeSpan.FromSeconds(3));
            return s._hwnd == IntPtr.Zero ? null : s;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Changes the text of the second line; ok = green.</summary>
    public void SetStatus(string status, bool ok = false)
    {
        _status = status;
        _ok = ok;
        if (_hwnd != IntPtr.Zero) InvalidateRect(_hwnd, IntPtr.Zero, true);
    }

    public void Dispose()
    {
        if (_hwnd != IntPtr.Zero) PostMessage(_hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(TimeSpan.FromSeconds(2));
    }

    private void Run()
    {
        try
        {
            try { SetProcessDPIAware(); } catch (Exception) { }
            var hInst = GetModuleHandle(null);
            var wc = new WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(Proc),
                hInstance = hInst,
                hCursor = LoadCursor(IntPtr.Zero, IDC_ARROW),
                lpszClassName = ClassName,
            };
            RegisterClassEx(ref wc); // a second call in the same process fails harmlessly

            var screen = GetDC(IntPtr.Zero);
            _scale = GetDeviceCaps(screen, LOGPIXELSX) / 96f;
            ReleaseDC(IntPtr.Zero, screen);

            int w = S(440), h = S(150);
            int x = (GetSystemMetrics(SM_CXSCREEN) - w) / 2, y = (GetSystemMetrics(SM_CYSCREEN) - h) / 2;
            _current = this;
            _hwnd = CreateWindowEx(WS_EX_TOPMOST | WS_EX_TOOLWINDOW, ClassName, "Starmetry", WS_POPUP,
                x, y, w, h, IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);
            _created.Set();
            if (_hwnd == IntPtr.Zero) return;
            ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
            UpdateWindow(_hwnd);

            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        catch (Exception)
        {
            _created.Set();
        }
    }

    private int S(int v) => (int)Math.Round(v * _scale);

    private static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_PAINT:
                _current?.Paint(hwnd);
                return IntPtr.Zero;
            case WM_ERASEBKGND:
                return (IntPtr)1; // everything in WM_PAINT, no flicker
            case WM_DESTROY:
                PostQuitMessage(0);
                return IntPtr.Zero;
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void Paint(IntPtr hwnd)
    {
        var hdc = BeginPaint(hwnd, out var ps);
        try
        {
            GetClientRect(hwnd, out var rc);
            var bg = CreateSolidBrush(Rgb(0x16, 0x1b, 0x22)); // --panel
            FillRect(hdc, ref rc, bg);
            DeleteObject(bg);
            // no coloured bar at the top – the same border on all sides (colour --line)
            var line = CreateSolidBrush(Rgb(0x2d, 0x35, 0x40));
            FrameRect(hdc, ref rc, line);
            DeleteObject(line);

            int pad = S(24), iconSize = S(64);
            var exe = Environment.ProcessPath;
            if (exe is not null && ExtractIconEx(exe, 0, out var big, out _, 1) > 0 && big != IntPtr.Zero)
            {
                DrawIconEx(hdc, pad, (rc.Bottom - iconSize) / 2, big, iconSize, iconSize, 0, IntPtr.Zero, DI_NORMAL);
                DestroyIcon(big);
            }

            SetBkMode(hdc, TRANSPARENT);
            int left = pad + iconSize + S(20);
            var title = CreateFont(-S(30), 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
            var small = CreateFont(-S(15), 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");

            var old = SelectObject(hdc, title);
            SetTextColor(hdc, Rgb(0xe6, 0xed, 0xf3)); // --text
            var r1 = new RECT { Left = left, Top = S(34), Right = rc.Right - pad, Bottom = S(76) };
            DrawText(hdc, "Starmetry", -1, ref r1, DT_SINGLELINE | DT_LEFT | DT_VCENTER);

            SelectObject(hdc, small);
            SetTextColor(hdc, _ok ? Rgb(0x3f, 0xb9, 0x50) : Rgb(0x8b, 0x94, 0x9e)); // --ok / --muted
            var r2 = new RECT { Left = left, Top = S(82), Right = rc.Right - pad, Bottom = S(112) };
            DrawText(hdc, _status, -1, ref r2, DT_SINGLELINE | DT_LEFT | DT_VCENTER | DT_END_ELLIPSIS);

            SelectObject(hdc, old);
            DeleteObject(title);
            DeleteObject(small);
        }
        finally
        {
            EndPaint(hwnd, ref ps);
        }
    }

    private static uint Rgb(byte r, byte g, byte b) => (uint)(r | (g << 8) | (b << 16));

    // ---------------- Win32 ----------------
    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_TOPMOST = 0x00000008, WS_EX_TOOLWINDOW = 0x00000080;
    private const int SW_SHOWNOACTIVATE = 4, SM_CXSCREEN = 0, SM_CYSCREEN = 1, LOGPIXELSX = 88, TRANSPARENT = 1;
    private const uint WM_DESTROY = 0x0002, WM_PAINT = 0x000F, WM_CLOSE = 0x0010, WM_ERASEBKGND = 0x0014;
    private const uint DT_LEFT = 0, DT_VCENTER = 0x4, DT_SINGLELINE = 0x20, DT_END_ELLIPSIS = 0x8000, DI_NORMAL = 3;
    private static readonly IntPtr IDC_ARROW = 32512;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize, style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PAINTSTRUCT
    {
        public IntPtr hdc;
        public int fErase;
        public RECT rcPaint;
        public int fRestore, fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] rgbReserved;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] private static extern bool UpdateWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DispatchMessage(ref MSG msg);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, bool erase);
    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr hwnd, out PAINTSTRUCT ps);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr hwnd, ref PAINTSTRUCT ps);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out RECT rc);
    [DllImport("user32.dll")] private static extern int FillRect(IntPtr hdc, ref RECT rc, IntPtr brush);
    [DllImport("user32.dll")] private static extern int FrameRect(IntPtr hdc, ref RECT rc, IntPtr brush);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int DrawText(IntPtr hdc, string text, int len, ref RECT rc, uint format);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursor(IntPtr inst, IntPtr name);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr icon, int w, int h, uint step, IntPtr brush, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint ExtractIconEx(string file, int index, out IntPtr large, out IntPtr small, uint count);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(IntPtr hdc, int index);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(uint color);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr hdc, int mode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr hdc, uint color);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFont(int h, int w, int esc, int orient, int weight, uint italic, uint underline, uint strike,
        uint charset, uint outPrec, uint clipPrec, uint quality, uint pitch, string face);
}
