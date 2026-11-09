using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Sol.Infrastructure.Windows;

public static class TunReadiness
{
    public readonly record struct Route(uint Destination, uint Mask, uint InterfaceIndex);
    public static bool CoversIPv4(uint index, IEnumerable<Route> routes)
    {
        var owned = routes.Where(route => route.InterfaceIndex == index).ToArray();
        return owned.Any(route => route.Destination == 0 && route.Mask == 0) ||
            owned.Any(route => route.Destination == 0 && route.Mask == 128) && owned.Any(route => route.Destination == 128 && route.Mask == 128);
    }
    public static bool IsReady()
    {
        try
        {
            var adapter = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(adapter => adapter.Name == "SOL-TUN" && adapter.OperationalStatus == OperationalStatus.Up);
            if (adapter is null || !adapter.GetIPProperties().UnicastAddresses.Any(address => address.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address.Address))) return false;
            var index = adapter.GetIPProperties().GetIPv4Properties()?.Index;
            if (index is null) return false;
            var size = 0;GetIpForwardTable(0, ref size, false);
            if (size is < 4 or > 1048576) return false;
            var table = Marshal.AllocHGlobal(size);
            try
            {
                if (GetIpForwardTable(table, ref size, false) != 0) return false;
                var count = Marshal.ReadInt32(table);
                if (count < 0 || count > (size - 4) / 56) return false;
                var routes = new List<Route>();
                for (var i = 0; i < count; i++)
                {
                    var row = table + 4 + i * 56;
                    if (Marshal.ReadInt32(row, 20) == 2) continue;
                    routes.Add(new(unchecked((uint)Marshal.ReadInt32(row)), unchecked((uint)Marshal.ReadInt32(row, 4)), unchecked((uint)Marshal.ReadInt32(row, 16))));
                }
                return CoversIPv4((uint)index.Value, routes);
            }
            finally { Marshal.FreeHGlobal(table); }
        }
        catch (NetworkInformationException) { return false; }
    }
    [DllImport("iphlpapi.dll", SetLastError = true)] private static extern uint GetIpForwardTable(nint table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool order);
}
