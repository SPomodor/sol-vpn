using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Sol.Core.Diagnostics;
using Sol.Core.Engines;
using Sol.Infrastructure.Mihomo;
using Sol.Core.Connections;
using Sol.Core.Settings;

namespace Sol.Engine.Tests;

public sealed partial class EngineLifecycleTests : IDisposable
{
    private sealed class NoSystemAccess : ISystemProxySettings
    {
        public SystemProxyState Read() => throw new InvalidOperationException("Test must never read Windows proxy settings.");
        public void Write(SystemProxyState state) => throw new InvalidOperationException("Test must never change Windows proxy settings.");
    }
    private sealed class EmptyJournal : IProxyJournalStore
    {
        public ProxyJournalSnapshot Load() => new(Guid.Empty, new());
        public ProxyJournalSnapshot Save(ProxyJournal value, Guid revision) => throw new InvalidOperationException("Local-only test must not acquire a system proxy lease.");
    }
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SOL.Engine.Tests", Guid.NewGuid().ToString("N"));
    private static string Binary
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "engines", "mihomo.json"))) directory = directory.Parent;
            return Path.Combine(directory?.FullName ?? throw new InvalidOperationException("Repository root missing."), "artifacts", "engines", "mihomo", "mihomo.exe");
        }
    }
    private static int FreePort()
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            try
            {
                using var udp = new UdpClient(AddressFamily.InterNetwork);udp.ExclusiveAddressUse = true;
                udp.Client.Bind(new IPEndPoint(IPAddress.Loopback, port));return port;
            }
            catch (SocketException) { } // Mixed binds TCP and UDP; Windows may reserve a UDP range independently.
        }
        throw new InvalidOperationException("No free local TCP/UDP test port.");
    }
    private static string Config(int port, string secret) => JsonSerializer.Serialize(new Dictionary<string, object>
    {
        ["external-controller"] = $"127.0.0.1:{port}", ["secret"] = secret,
        ["mixed-port"] = 0, ["port"] = 0, ["socks-port"] = 0,
        ["allow-lan"] = false, ["ipv6"] = false, ["log-level"] = "info",
        ["tun"] = new { enable = false }, ["dns"] = new { enable = false },
        ["rules"] = new[] { "MATCH,REJECT" }
    });

    [Fact]
    public async Task RealEngineStartsAuthenticatesRejectsDuplicateStopsAndRestarts()
    {
        using var diagnostics = new MihomoDiagnostics();
        await using var engine = new MihomoEngine(Binary, _directory, diagnostics);
        var port = FreePort();
        var secret = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        await engine.StartAsync(Config(port, secret), port, secret, default);
        Assert.Equal(EnginePhase.Running, engine.Snapshot.Phase);
        Assert.Contains("1.19.33", engine.Snapshot.Version);
        using var child = Process.GetProcessById(engine.Snapshot.ProcessId!.Value);
        Assert.Equal(EngineReadinessStatus.Unauthorized, (await diagnostics.CheckAsync(port, "incorrect", default)).Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.StartAsync(Config(port, secret), port, secret, default));
        Assert.False(child.HasExited);
        await engine.StopAsync();
        Assert.True(child.HasExited);
        Assert.Equal(EnginePhase.Stopped, engine.Snapshot.Phase);
        Assert.False(File.Exists(Path.Combine(_directory, "config.json")));
        Assert.DoesNotContain(engine.RecentLogs, line => line.Contains(secret));
        await engine.StartAsync(Config(port, secret), port, secret, default);
        Assert.Equal(EnginePhase.Running, engine.Snapshot.Phase);
    }

    [Fact]
    public async Task InvalidConfigurationCannotReachRunningState()
    {
        using var diagnostics = new MihomoDiagnostics();
        await using var engine = new MihomoEngine(Binary, _directory, diagnostics);
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.StartAsync("{\"mixed-port\":\"invalid\"}", FreePort(), new string('a', 64), default));
        Assert.Equal(EnginePhase.Faulted, engine.Snapshot.Phase);
        Assert.Null(engine.Snapshot.ProcessId);
        Assert.False(File.Exists(Path.Combine(_directory, "config.json")));
    }

    [Fact]
    public async Task UnexpectedExitIsReportedAsFaulted()
    {
        using var diagnostics = new MihomoDiagnostics();
        await using var engine = new MihomoEngine(Binary, _directory, diagnostics);
        var faulted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.Changed += state => { if (state.Phase == EnginePhase.Faulted) faulted.TrySetResult(); };
        var port = FreePort();
        var secret = new string('b', 64);
        await engine.StartAsync(Config(port, secret), port, secret, default);
        using var child = Process.GetProcessById(engine.Snapshot.ProcessId!.Value);
        child.Kill();
        await faulted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(EnginePhase.Faulted, engine.Snapshot.Phase);
    }

    [Fact]
    public async Task CompiledProfilesAndRulesAreAcceptedByRealMihomoWithoutSystemCapture()
    {
        var input = new Sol.Infrastructure.Profiles.ProxyImporter().Parse("socks5://127.0.0.1:1080#Isolated")[0];
        var profile = new Sol.Core.Profiles.ProxyProfile("test", "local", input.Name, input.Parameters);
        var port = FreePort();
        var secret = new string('t', 64);
        var configuration = MihomoConfiguration.Compose([profile], "test", new(port, FreePort(), secret),
            [new("test", Sol.Core.Routing.RouteKind.Domain, "example.org", Sol.Core.Routing.RouteAction.Reject)]);
        using var diagnostics = new MihomoDiagnostics();
        await using var engine = new MihomoEngine(Binary, _directory, diagnostics);
        await engine.StartAsync(configuration, port, secret, default);
        Assert.Equal(EnginePhase.Running, engine.Snapshot.Phase);
    }

    [Fact]
    public async Task RealConnectionCanSwitchServersWithoutRestartingEngineOrTouchingSystemProxy()
    {
        var data = new Sol.Infrastructure.Profiles.ProxyImporter().Parse("socks5://127.0.0.1:1080#Isolated")[0];
        Sol.Core.Profiles.ProxyProfile[] profiles = [new("one", "local", "One", data.Parameters), new("two", "local", "Two", data.Parameters)];
        using var diagnostics = new MihomoDiagnostics();
        using var control = new MihomoControl();
        await using var engine = new MihomoEngine(Binary, _directory, diagnostics);
        var proxy = new SystemProxyCoordinator(new NoSystemAccess(), new EmptyJournal(), new(Guid.NewGuid(), 0, DateTimeOffset.UtcNow), _ => false);
        var preferences = new UserPreferences { ControllerPort = FreePort(), MixedPort = FreePort() };
        await using var connection = new MihomoConnectionService(engine, control, proxy, () => preferences, () => false);
        var request = new ConnectionRequest(profiles, "one", CaptureMode.LocalOnly, false, true, false, [], []);
        await connection.ConnectAsync(request, false, default);
        Assert.Equal(ConnectionPhase.Connected, connection.Snapshot.Phase);
        var pid = engine.Snapshot.ProcessId;
        await connection.SwitchAsync(request with { SelectedId = "two" }, default);
        Assert.Equal("two", connection.Snapshot.ActiveProfileId);
        Assert.Equal(pid, engine.Snapshot.ProcessId);
        await connection.DisconnectAsync();
        Assert.Equal(EnginePhase.Stopped, engine.Snapshot.Phase);
    }

    [Fact]
    public async Task TamperedExecutableIsRejectedBeforeExecution()
    {
        Directory.CreateDirectory(_directory);
        var fake = Path.Combine(_directory, "not-mihomo.exe");
        await File.WriteAllTextAsync(fake, "untrusted executable");
        using var diagnostics = new MihomoDiagnostics();
        await using var engine = new MihomoEngine(fake, Path.Combine(_directory, "runtime"), diagnostics);
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.StartAsync("{}", FreePort(), new string('c', 64), default));
        Assert.Equal(EnginePhase.Faulted, engine.Snapshot.Phase);
    }
    [Fact]
    public async Task RespondingControllerWithFailedMixedListenerCannotReportConnected()
    {
        using var occupied = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };occupied.Start();
        var mixedPort = ((IPEndPoint)occupied.LocalEndpoint).Port;
        var imported = new Sol.Infrastructure.Profiles.ProxyImporter().Parse("socks5://127.0.0.1:1080#Isolated")[0];
        var profile = new Sol.Core.Profiles.ProxyProfile("one", "local", "One", imported.Parameters);
        using var diagnostics = new MihomoDiagnostics();using var control = new MihomoControl();
        await using var engine = new MihomoEngine(Binary, _directory, diagnostics);
        var proxy = new SystemProxyCoordinator(new NoSystemAccess(), new EmptyJournal(), new(Guid.NewGuid(), 0, DateTimeOffset.UtcNow), _ => false);
        var preferences = new UserPreferences { ControllerPort = FreePort(), MixedPort = mixedPort };
        await using var connection = new MihomoConnectionService(engine, control, proxy, () => preferences, () => false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.ConnectAsync(
            new([profile], "one", CaptureMode.LocalOnly, false, true, false, [], []), false, default));
        Assert.Equal(ConnectionPhase.Faulted, connection.Snapshot.Phase);
        Assert.Equal(EnginePhase.Stopped, engine.Snapshot.Phase);
        Assert.Contains(engine.RecentLogs, line => line.Contains("Mixed", StringComparison.OrdinalIgnoreCase) && line.Contains("error", StringComparison.OrdinalIgnoreCase));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task PersistedNullRealityShortIdStartsRealCoreWithoutSystemCapture()
    {
        // Reproduce the real subscription failure: an absent SID persisted as the text "null".
        var key = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var parameters = JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["type"] = "vless", ["server"] = "example.org", ["port"] = 443,
            ["uuid"] = "11111111-1111-4111-8111-111111111111", ["tls"] = true, ["client-fingerprint"] = "chrome",
            ["reality-opts"] = new Dictionary<string, string> { ["public-key"] = key, ["short-id"] = "null" }
        });
        var profile = new Sol.Core.Profiles.ProxyProfile("one", "sub", "Test", parameters);
        var port = FreePort();var mixed = FreePort();while (mixed == port) mixed = FreePort();
        var secret = new string('s', 64);
        var config = MihomoConfiguration.Compose([profile], profile.Id, new(port, mixed, secret));
        using var diagnostics = new MihomoDiagnostics();using var control = new MihomoControl();
        await using var engine = new MihomoEngine(Binary, _directory, diagnostics);
        await engine.StartAsync(config, port, secret, default);
        await control.VerifyListenersAsync(port, secret, mixed, false, default);
        Assert.Equal(EnginePhase.Running, engine.Snapshot.Phase);
        await engine.StopAsync();
    }

    [Fact]
    public async Task RealCoreSniffsDomainOnIpConnectionAndUsesDirectForUnmatchedTraffic()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));var token = deadline.Token;
        var targetPort = 8181;
        TcpListener targetListener;
        while (true)
        {
            targetListener = new TcpListener(IPAddress.Loopback, targetPort);
            try { targetListener.Start();break; }
            catch (SocketException) { targetListener.Stop();if (++targetPort > 8281) throw; }
        }
        using var target = targetListener;
        var accepted = 0;
        var serve = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    using var client = await target.AcceptTcpClientAsync(token);Interlocked.Increment(ref accepted);
                    var received = await client.GetStream().ReadAsync(new byte[4096], token);if (received == 0) continue;
                    await client.GetStream().WriteAsync(System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK"), token);
                }
            }
            catch (OperationCanceledException) { }
        });
        var proxy = new Sol.Core.Profiles.ProxyProfile("one", "sub", "Unavailable VPN", JsonSerializer.SerializeToElement(new { type = "socks5", server = "127.0.0.1", port = 9 }));
        var controller = FreePort();var mixed = FreePort();while (mixed == controller) mixed = FreePort();var secret = new string('s', 64);
        var config = MihomoConfiguration.Compose([proxy], proxy.Id, new(controller, mixed, secret),
            [new("deny", Sol.Core.Routing.RouteKind.FullDomain, "blocked.example", Sol.Core.Routing.RouteAction.Reject)]);
        using var diagnostics = new MihomoDiagnostics();await using var engine = new MihomoEngine(Binary, _directory, diagnostics);
        await engine.StartAsync(config, controller, secret, token);
        using var control = new MihomoControl();
        await control.VerifyListenersAsync(controller, secret, mixed, false, token);
        async Task<string?> Request(string host)
        {
            using var client = new TcpClient();await client.ConnectAsync(IPAddress.Loopback, mixed, token);var stream = client.GetStream();
            await stream.WriteAsync(new byte[] { 5, 1, 0 }, token);await stream.ReadExactlyAsync(new byte[2], token);
            await stream.WriteAsync(new byte[] { 5, 1, 0, 1, 127, 0, 0, 1, (byte)(targetPort >> 8), (byte)targetPort }, token);
            await stream.ReadExactlyAsync(new byte[10], token);
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes($"GET / HTTP/1.1\r\nHost: {host}\r\nConnection: close\r\n\r\n"), token);
            using var reader = new StreamReader(stream);
            try { return await reader.ReadLineAsync(token); } catch (IOException) { return null; }
        }
        try
        {
            Assert.Equal("HTTP/1.1 200 OK", await Request("allowed.example"));
            Assert.Null(await Request("blocked.example"));
            Assert.Equal(1, Volatile.Read(ref accepted));
        }
        finally { deadline.Cancel();await serve; }
    }
}
