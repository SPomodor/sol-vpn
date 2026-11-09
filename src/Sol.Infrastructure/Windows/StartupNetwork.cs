using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Sol.Infrastructure.Windows;

public static class StartupNetwork
{
    // Read-only readiness check. Never sends traffic or changes routes/DNS.
    public static string? Uplink()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces().Where(adapter => adapter.Name != "SOL-TUN" && adapter.OperationalStatus == OperationalStatus.Up &&
                adapter.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)
                .Where(adapter => adapter.GetIPProperties().GatewayAddresses.Any(gateway => gateway.Address.AddressFamily == AddressFamily.InterNetwork && !gateway.Address.Equals(IPAddress.Any)))
                .Where(adapter => adapter.GetIPProperties().UnicastAddresses.Any(address => address.Address.AddressFamily == AddressFamily.InterNetwork && !address.Address.Equals(IPAddress.Any) && !IPAddress.IsLoopback(address.Address)))
                .Select(adapter => adapter.Id + ":" + string.Join(',', adapter.GetIPProperties().UnicastAddresses.Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork).Select(address => address.Address)))
                .Order(StringComparer.Ordinal).FirstOrDefault();
        }
        catch (NetworkInformationException) { return null; }
    }
    public static async Task<bool> WaitAsync(CancellationToken token)
    {
        string? previous = null;
        for (var i = 0; i < 45; i++)
        {
            token.ThrowIfCancellationRequested();var current = Uplink();
            if (current is not null && current == previous) return true;
            previous = current;await Task.Delay(1000, token).ConfigureAwait(false);
        }
        return false;
    }
}
