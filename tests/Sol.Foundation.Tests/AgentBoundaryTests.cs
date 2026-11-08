using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Sol.Core.Connections;
using Sol.Core.Profiles;
using Sol.Core.Zapret;
using Sol.Infrastructure.Agent;

namespace Sol.Foundation.Tests;

public sealed class AgentBoundaryTests
{
    [Fact]
    public void InterfaceStartupPreferenceDoesNotChangeAgentWireContract()
    {
        var payload = AgentProtocol.Pack(new Sol.Core.Settings.UserPreferences { StartInterfaceInTray = false });
        Assert.False(payload.TryGetProperty("StartInterfaceInTray", out _));
        Assert.False(payload.TryGetProperty("RestoreVpnAfterRestart", out _));
        Assert.False(payload.TryGetProperty("VpnWasConnected", out _));
        Assert.False(payload.TryGetProperty("RestoreTelegramAfterRestart", out _));
        Assert.False(payload.TryGetProperty("RestoreZapretAfterRestart", out _));
        Assert.False(payload.TryGetProperty("TelegramWasRunning", out _));
        Assert.False(payload.TryGetProperty("ZapretWasRunning", out _));
        Assert.False(payload.TryGetProperty("SuspendTelegramRules", out _));
    }
    [Fact]
    public async Task FramesRoundtripAndRejectOversizedLengthBeforeAllocating()
    {
        var request = new AgentRequest(AgentProtocol.Version, Guid.NewGuid(), AgentOperation.Status, AgentProtocol.Pack(false));
        using var stream = new MemoryStream();await AgentProtocol.WriteAsync(stream, request, default);stream.Position = 0;
        var decoded = await AgentProtocol.ReadAsync<AgentRequest>(stream, default);
        Assert.Equal(request.Id, decoded.Id);Assert.Equal(request.Operation, decoded.Operation);
        var header = new byte[4];BinaryPrimitives.WriteInt32LittleEndian(header, AgentProtocol.MaxFrame + 1);using var invalid = new MemoryStream(header);
        await Assert.ThrowsAsync<InvalidDataException>(() => AgentProtocol.ReadAsync<AgentRequest>(invalid, default));
    }
    [Fact]
    public async Task TruncatedFramesAndUnknownOperationsFailClosed()
    {
        using var truncated = new MemoryStream(new byte[] { 10, 0, 0, 0, 1 });
        await Assert.ThrowsAsync<EndOfStreamException>(() => AgentProtocol.ReadAsync<AgentRequest>(truncated, default));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<AgentRequest>("""{"Version":1,"Id":"00000000-0000-0000-0000-000000000001","Operation":"ExecuteShell","Payload":{}}""", AgentProtocol.Json));
    }
    [Fact]
    public void PipeAclAllowsOnlyOwnerAndSystemAndExplicitlyDeniesNetwork()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var rules = AgentServer.CreateSecurity(identity.User!).GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToArray();
        Assert.Equal(3, rules.Length);
        Assert.Contains(rules, r => r.AccessControlType == AccessControlType.Deny && ((SecurityIdentifier)r.IdentityReference).IsWellKnown(WellKnownSidType.NetworkSid));
        Assert.All(rules.Where(r => r.AccessControlType == AccessControlType.Allow), r => Assert.True(r.IdentityReference == identity.User || ((SecurityIdentifier)r.IdentityReference).IsWellKnown(WellKnownSidType.LocalSystemSid)));
    }
    private static ConnectionRequest Request(string json) => new([new ProxyProfile("server-1", "sub-1", "Test", JsonDocument.Parse(json).RootElement.Clone())], "server-1", CaptureMode.LocalOnly, true, true, false, [], []);
    [Theory]
    [InlineData("""{"type":"socks5","server":"127.0.0.1","port":9,"ws-opts":{"client-key":"C:/private.key"}}""")]
    [InlineData("""{"type":"ss","server":"127.0.0.1","port":9,"plugin":"C:/evil.exe"}""")]
    public void PrivilegedProfilesCannotLoadFilesOrExecutables(string json) => Assert.Throws<InvalidDataException>(() => AgentInputPolicy.Normalize(Request(json)));
    [Fact]
    public void ProxyImporterIsReusedAndUntrustedGlobalSettingsCannotReachEngine()
    {
        var normalized = AgentInputPolicy.Normalize(Request("""{"type":"socks5","server":"127.0.0.1","port":9,"external-controller":"0.0.0.0:1234","allow-lan":true}"""));
        var proxy = Assert.Single(normalized.Profiles).Parameters;
        Assert.False(proxy.TryGetProperty("external-controller", out _));Assert.False(proxy.TryGetProperty("allow-lan", out _));
        Assert.Equal("socks5", proxy.GetProperty("type").GetString());
    }
    [Fact]
    public void IdsAndZapretHostlistPathsCannotEscapeServiceDirectory()
    {
        var request = Request("""{"type":"socks5","server":"127.0.0.1","port":9}""");
        Assert.Throws<InvalidDataException>(() => AgentInputPolicy.Normalize(request with { Profiles = [request.Profiles[0] with { Id = "../../outside" }] }));
        Assert.Throws<InvalidDataException>(() => AgentInputPolicy.Validate(new ZapretRequest(new ZapretOptions(RuleHostList: "C:/Windows/secret"), false, [], [])));
    }
    [Fact]
    public async Task SnapshotCacheRejectsOutOfOrderRepliesAndRetiredServiceInstances()
    {
        var first = new AgentStatus(new(ConnectionPhase.Connected), new(), false, [], false, 1443, "", null, [], [], Guid.NewGuid(), CaptureMode.Tun, 17890, 5);
        await using var session = new AgentSession(first, poll: false);
        var changes = 0;session.Changed += _ => changes++;
        session.Apply(first with { Revision = 4, Connection = new(ConnectionPhase.Disconnected) });
        Assert.Equal(ConnectionPhase.Connected, session.State.Connection.Phase);Assert.Equal(0, changes);
        var restarted = first with { InstanceId = Guid.NewGuid(), Revision = 1, Connection = new(ConnectionPhase.Disconnected) };
        session.Apply(restarted);session.Apply(first with { Revision = 6 });
        Assert.Equal(restarted.InstanceId, session.State.InstanceId);Assert.Equal(1, changes);
    }
}
