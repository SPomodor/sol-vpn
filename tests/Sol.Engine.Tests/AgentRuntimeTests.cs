using System.Text.Json;
using Sol.Core.Connections;
using Sol.Core.Profiles;
using Sol.Core.Settings;
using Sol.Infrastructure.Agent;

namespace Sol.Engine.Tests;

public sealed partial class EngineLifecycleTests
{
    [Fact]
    public async Task AgentRuntimeOwnsRealLocalCoreAndKeepsControllerSecretOutOfSnapshots()
    {
        var binaries = Path.Combine(_directory, "bundle");Directory.CreateDirectory(Path.Combine(binaries, "engines"));
        File.Copy(Binary, Path.Combine(binaries, "engines", "mihomo.exe"));
        await using var runtime = new AgentRuntime(Path.Combine(_directory, "agent"), binaries);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));var token = timeout.Token;
        var controller = FreePort();var mixed = FreePort();while (mixed == controller) mixed = FreePort();
        var prefs = new UserPreferences { ControllerPort = controller, MixedPort = mixed };
        var profile = new ProxyProfile("one", "sub", "Local test", JsonSerializer.SerializeToElement(new { type = "socks5", server = "127.0.0.1", port = 9 }));
        var request = new ConnectionRequest([profile], profile.Id, CaptureMode.LocalOnly, true, true, false, [], []);
        var connected = AgentProtocol.Unpack<AgentStatus>(await runtime.ExecuteAsync(AgentOperation.Connect, AgentProtocol.Pack(new AgentConnect(request, prefs)), token));
        Assert.Equal(ConnectionPhase.Connected, connected.Connection.Phase);
        var config = Directory.GetFiles(Path.Combine(_directory, "agent"), "config.json", SearchOption.AllDirectories).Single();
        using var document = JsonDocument.Parse(File.ReadAllText(config));var secret = document.RootElement.GetProperty("secret").GetString()!;
        Assert.DoesNotContain(secret, AgentProtocol.Pack(connected).GetRawText());
        Assert.False(document.RootElement.GetProperty("tun").GetProperty("enable").GetBoolean());
        var switched = AgentProtocol.Unpack<AgentStatus>(await runtime.ExecuteAsync(AgentOperation.Switch, AgentProtocol.Pack(new AgentConnect(request with { Global = false }, prefs)), token));
        Assert.Equal(ConnectionPhase.Connected, switched.Connection.Phase);Assert.Equal(connected.InstanceId, switched.InstanceId);
        Assert.True(switched.Revision > connected.Revision);
        await runtime.ExecuteAsync(AgentOperation.Disconnect, AgentProtocol.Pack(false), token);
        Assert.False(File.Exists(config));
    }
}
