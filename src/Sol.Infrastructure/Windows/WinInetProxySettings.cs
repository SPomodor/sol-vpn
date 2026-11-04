using System.ComponentModel;
using System.Runtime.InteropServices;
using Sol.Core.Connections;

namespace Sol.Infrastructure.Windows;

public sealed class WinInetProxySettings : ISystemProxySettings
{
    public WinInetProxySettings()
    {
        if (!Environment.Is64BitProcess) throw new PlatformNotSupportedException("SOL поддерживает только 64-разрядную Windows.");
    }
    public SystemProxyState Read()
    {
        var size = Marshal.SizeOf<Option>();
        var buffer = Marshal.AllocHGlobal(size * 4);
        for (var i = 0; i < 4; i++) Marshal.StructureToPtr(new Option { Id = i + 1 }, buffer + size * i, false);
        var list = new OptionList { Size = Marshal.SizeOf<OptionList>(), Count = 4, Options = buffer };
        var length = list.Size;
        try
        {
            if (!InternetQueryOption(0, 75, ref list, ref length)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось прочитать системный прокси.");
            var flags = Marshal.PtrToStructure<Option>(buffer).Value.ToInt32();
            string Get(int index) => Marshal.PtrToStringUni(Marshal.PtrToStructure<Option>(buffer + size * index).Value) ?? "";
            return new(flags, Get(1), Get(2), Get(3));
        }
        finally
        {
            for (var i = 1; i < 4; i++)
            {
                var pointer = Marshal.PtrToStructure<Option>(buffer + size * i).Value;
                if (pointer != 0) GlobalFree(pointer);
            }
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Write(SystemProxyState state)
    {
        var size = Marshal.SizeOf<Option>();
        var buffer = Marshal.AllocHGlobal(size * 4);
        nint[] values = [(nint)state.Flags, Marshal.StringToHGlobalUni(state.Server), Marshal.StringToHGlobalUni(state.Bypass), Marshal.StringToHGlobalUni(state.AutoConfigUrl)];
        try
        {
            for (var i = 0; i < values.Length; i++) Marshal.StructureToPtr(new Option { Id = i + 1, Value = values[i] }, buffer + size * i, false);
            var list = new OptionList { Size = Marshal.SizeOf<OptionList>(), Count = 4, Options = buffer };
            if (!InternetSetOptions(0, 75, ref list, list.Size)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось изменить системный прокси.");
            InternetNotify(0, 39, 0, 0);
            InternetNotify(0, 37, 0, 0);
        }
        finally
        {
            for (var i = 1; i < values.Length; i++) Marshal.FreeHGlobal(values[i]);
            Marshal.FreeHGlobal(buffer);
        }
    }
    [StructLayout(LayoutKind.Sequential)] private struct Option { public int Id; public nint Value; }
    [StructLayout(LayoutKind.Sequential)] private struct OptionList { public int Size; public nint Connection; public int Count, Error; public nint Options; }
    [DllImport("wininet.dll", EntryPoint = "InternetQueryOptionW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool InternetQueryOption(nint internet, int option, ref OptionList buffer, ref int length);
    [DllImport("wininet.dll", EntryPoint = "InternetSetOptionW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool InternetSetOptions(nint internet, int option, ref OptionList buffer, int length);
    [DllImport("wininet.dll", EntryPoint = "InternetSetOptionW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool InternetNotify(nint internet, int option, nint buffer, int length);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint memory);
}
