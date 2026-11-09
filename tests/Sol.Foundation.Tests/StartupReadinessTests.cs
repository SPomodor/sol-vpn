using System.Net;
using System.Net.Sockets;
using System.Text;
using Sol.Infrastructure.Mihomo;
using Sol.Infrastructure.Windows;

namespace Sol.Foundation.Tests;

public sealed class StartupReadinessTests
{
    [Fact]
    public void TunRoutesMustCoverIpv4OnTheTunInterfaceNotAnotherVpn()
    {
        Assert.False(TunReadiness.CoversIPv4(7, [new(0, 0, 8)]));
        Assert.False(TunReadiness.CoversIPv4(7, [new(0, 128, 7)]));
        Assert.True(TunReadiness.CoversIPv4(7, [new(0, 128, 7), new(128, 128, 7)]));
        Assert.True(TunReadiness.CoversIPv4(7, [new(0, 0, 7)]));
    }
    [Fact]
    public async Task ConfiguredPortInApiCannotReplaceSuccessfulSocksHandshake()
    {
        using var stop = new CancellationTokenSource();
        using var api = new TcpListener(IPAddress.Loopback, 0);api.Start();
        using var unresponsive = new TcpListener(IPAddress.Loopback, 0);unresponsive.Start();
        var port = ((IPEndPoint)api.LocalEndpoint).Port;var mixed = ((IPEndPoint)unresponsive.LocalEndpoint).Port;
        var serving = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    using var client = await api.AcceptTcpClientAsync(stop.Token);var stream = client.GetStream();
                    using var reader = new StreamReader(stream, leaveOpen: true);
                    while (await reader.ReadLineAsync(stop.Token) is { Length: > 0 }) { }
                    var json = $"{{\"mixed-port\":{mixed},\"tun\":{{\"enable\":false}}}}";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {json.Length}\r\nConnection: close\r\n\r\n{json}"), stop.Token);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        });
        try
        {
            using var control = new MihomoControl();
            await Assert.ThrowsAsync<InvalidOperationException>(() => control.VerifyListenersAsync(port, "secret", mixed, false, default));
        }
        finally { stop.Cancel();await serving; }
    }
}
