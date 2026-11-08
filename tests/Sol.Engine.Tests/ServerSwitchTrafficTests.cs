using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Sol.Core.Connections;
using Sol.Core.Profiles;
using Sol.Core.Settings;
using Sol.Infrastructure.Mihomo;

namespace Sol.Engine.Tests;

public sealed partial class EngineLifecycleTests
{
    [Fact]
    public async Task SwitchingServerClosesOldFlowAndNewTrafficUsesNewOutboundWithoutRestart()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));var token = deadline.Token;
        using var first = new TcpListener(IPAddress.Loopback, 0);first.Start();
        using var second = new TcpListener(IPAddress.Loopback, 0);second.Start();
        async Task Headers(Stream stream)
        {
            var text = "";var value = new byte[1];
            while (!text.EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                await stream.ReadExactlyAsync(value, token);text += (char)value[0];
                if (text.Length > 8192) throw new InvalidDataException("Oversized local test header");
            }
        }
        async Task Serve(TcpListener listener, byte marker)
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync(token);var stream = client.GetStream();
                await Headers(stream);await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection established\r\n\r\n"), token);
                await stream.WriteAsync(new[] { marker }, token);
                while (await stream.ReadAsync(new byte[4096], token) > 0) { }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }
        var serving = Task.WhenAll(Serve(first, (byte)'A'), Serve(second, (byte)'B'));
        ProxyProfile Profile(string id, TcpListener listener) => new(id, "sub", id,
            JsonSerializer.SerializeToElement(new { type = "http", server = "127.0.0.1", port = ((IPEndPoint)listener.LocalEndpoint).Port }));
        var prefs = new UserPreferences { ControllerPort = FreePort(), MixedPort = FreePort() };
        while (prefs.ControllerPort == prefs.MixedPort) prefs = prefs with { MixedPort = FreePort() };
        var request = new ConnectionRequest([Profile("one", first), Profile("two", second)], "one", CaptureMode.LocalOnly, true, true, false, [], []);
        using var diagnostics = new MihomoDiagnostics();using var control = new MihomoControl();
        await using var engine = new MihomoEngine(Binary, _directory, diagnostics);
        var proxy = new SystemProxyCoordinator(new NoSystemAccess(), new EmptyJournal(), new(Guid.NewGuid(), 0, DateTimeOffset.UtcNow), _ => false);
        await using var connection = new MihomoConnectionService(engine, control, proxy, () => prefs, () => false);
        try
        {
            await connection.ConnectAsync(request, false, token);var pid = engine.Snapshot.ProcessId;
            async Task<TcpClient> Open(byte expected)
            {
                var client = new TcpClient();await client.ConnectAsync(IPAddress.Loopback, prefs.MixedPort, token);
                var stream = client.GetStream();await stream.WriteAsync(Encoding.ASCII.GetBytes("CONNECT example.com:443 HTTP/1.1\r\nHost: example.com:443\r\n\r\n"), token);
                await Headers(stream);await stream.WriteAsync(Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: example.com\r\n\r\n"), token);
                var marker = new byte[1];await stream.ReadExactlyAsync(marker, token);Assert.Equal(expected, marker[0]);return client;
            }
            using var oldFlow = await Open((byte)'A');
            await connection.SwitchAsync(request with { SelectedId = "two" }, token);
            var closed = false;
            try { closed = await oldFlow.GetStream().ReadAsync(new byte[1], token) == 0; }
            catch (IOException) { closed = true; } // TCP reset and EOF both prove the old tunnel was closed.
            Assert.True(closed);
            using var newFlow = await Open((byte)'B');Assert.Equal(pid, engine.Snapshot.ProcessId);
        }
        finally { deadline.Cancel();await serving; }
    }
}
