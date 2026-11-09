using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace Sol.Visual;

// Shell_NotifyIcon keeps the UI entirely WinUI/Win32; no WPF or WinForms host.
internal sealed class TrayIcon : IDisposable
{
    private const uint Callback = 0x8000 + 42;
    private readonly nint _window;
    private readonly SubclassProc _procedure;
    private readonly Action _show, _exit;
    private readonly Func<string[]> _states;
    private NotifyIconData _data;
    private bool _disposed;
    public TrayIcon(Window window, Action show, Action exit, Func<string[]> states)
    {
        _window = WinRT.Interop.WindowNative.GetWindowHandle(window);_show = show;_exit = exit;_states = states;_procedure = HandleMessage;
        _data = new NotifyIconData { Size = (uint)Marshal.SizeOf<NotifyIconData>(), Window = _window, Id = 1, Flags = 1 | 2 | 4, CallbackMessage = Callback,
            Icon = LoadImage(0, AppBrand.IconPath, 1, GetSystemMetrics(49), GetSystemMetrics(50), 0x10), Tip = "SOL · Открыть приложение", Info = "", InfoTitle = "" };
        if (_data.Icon == 0) throw new InvalidOperationException("Не удалось загрузить значок SOL.");
        if (!SetWindowSubclass(_window, _procedure, 42, 0)) { DestroyIcon(_data.Icon);throw new InvalidOperationException("Не удалось подключить системный трей."); }
        if (!Shell_NotifyIcon(0, ref _data)) { RemoveWindowSubclass(_window, _procedure, 42);DestroyIcon(_data.Icon);throw new InvalidOperationException("Не удалось создать значок в трее."); }
    }
    private nint HandleMessage(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == Callback)
        {
            if ((uint)lParam == 0x0203) _show();
            if ((uint)lParam == 0x0205)
            {
                var menu = CreatePopupMenu();
                try
                {
                    AppendMenu(menu, 0, 1, "Открыть SOL");
                    foreach (var state in _states()) AppendMenu(menu, 2, 0, state);
                    AppendMenu(menu, 0, 2, "Выход и восстановление сети");
                    GetCursorPos(out var point);SetForegroundWindow(hwnd);
                    var choice = TrackPopupMenuEx(menu, 0x0100 | 0x0002, point.X, point.Y, hwnd, 0);
                    if (choice == 1) _show();else if (choice == 2) _exit();
                }
                finally { DestroyMenu(menu); }
            }
            return 0;
        }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }
    public void Dispose()
    {
        if (_disposed) return;_disposed = true;Shell_NotifyIcon(2, ref _data);RemoveWindowSubclass(_window, _procedure, 42);DestroyIcon(_data.Icon);
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;public nint Window;public uint Id, Flags, CallbackMessage;public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;public Guid Guid;public nint BalloonIcon;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    private delegate nint SubclassProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);
    [DllImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowSubclass(nint hwnd, SubclassProc proc, nuint id, nuint data);
    [DllImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc proc, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint LoadImage(nint instance, string name, uint type, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool AppendMenu(nint menu, uint flags, nuint id, string text);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint hwnd, nint parameters);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(nint hwnd);
}
