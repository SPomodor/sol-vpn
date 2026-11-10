using System.Text.Json;
using Sol.Core.Connections;
using Sol.Core.Engines;
using Sol.Core.Profiles;
using Sol.Core.Settings;
using Sol.Infrastructure.Mihomo;

namespace Sol.Foundation.Tests;

public sealed class ConnectionTests
{
    private sealed class Proxy : ISystemProxySettings
    {
        public SystemProxyState State = new(5, "", "local", "https://example.org/private-pac-token");
        public int Writes;
        public SystemProxyState Read() => State;
        public void Write(SystemProxyState state) { Writes++; State = state; }
    }
    private sealed class Journal : IProxyJournalStore
    {
        private ProxyJournalSnapshot _state = new(Guid.Empty, new());
        public bool FailSave;
        public ProxyJournalSnapshot Load() => _state;
        public ProxyJournalSnapshot Save(ProxyJournal value, Guid revision)
        {
            if (FailSave) throw new IOException("disk unavailable");
            Assert.Equal(_state.Revision, revision);
            return _state = new(Guid.NewGuid(), value);
        }
    }
    private sealed class Engine : IMihomoEngine
    {
        public bool FailValidation;
        public int Starts, Stops;
        public string? StartedConfiguration;
        public EngineSnapshot Snapshot { get; private set; } = new(EnginePhase.Stopped);
        public event Action<EngineSnapshot>? Changed;
        public IReadOnlyList<string> RecentLogs => [];
        public Task ValidateAsync(string configuration, string secret, CancellationToken token)
        { if (FailValidation) throw new InvalidOperationException("invalid configuration"); return Task.CompletedTask; }
        public Task StartAsync(string configuration, int port, string secret, CancellationToken token)
        { Starts++;StartedConfiguration = configuration; Snapshot = new(EnginePhase.Running); Changed?.Invoke(Snapshot); return Task.CompletedTask; }
        public Task StopAsync(CancellationToken token = default)
        { Stops++; Snapshot = new(EnginePhase.Stopped); Changed?.Invoke(Snapshot); return Task.CompletedTask; }
        public Task RecordConfigurationAsync(string configuration, string secret, CancellationToken token) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private sealed class Control : IMihomoControl
    {
        public Task<IReadOnlyList<ProxyRuntime>> ReadProxyRuntimeAsync(int port, string secret, CancellationToken token) => Task.FromResult<IReadOnlyList<ProxyRuntime>>([]);
        public bool RejectListeners;
        public int ListenerFailures;
        public bool RejectTun;
        public int ReloadFailures, SelectFailures;
        public List<string> Calls = [];
        public Task VerifyListenersAsync(int port, string secret, int mixedPort, bool tun, CancellationToken token)
        { Calls.Add("verify-" + tun);if (ListenerFailures > 0) { ListenerFailures--;throw new InvalidOperationException("listener unavailable"); }return RejectListeners || RejectTun && tun ? throw new InvalidOperationException("listener unavailable") : Task.CompletedTask; }
        public string? Selected;
        public Task SelectAsync(int port, string secret, string name, CancellationToken token) { Calls.Add("select");if (SelectFailures > 0) { SelectFailures--;throw new InvalidOperationException("selection failed"); }Selected = name; return Task.CompletedTask; }
        public Task SetTunAsync(int port, string secret, bool enabled, CancellationToken token) { Calls.Add("tun-" + enabled);return Task.CompletedTask; }
        public Task ReloadAsync(int port, string secret, string configuration, CancellationToken token) { Calls.Add("reload");if (ReloadFailures > 0) { ReloadFailures--;throw new InvalidOperationException("reload failed"); }return Task.CompletedTask; }
        public Task SelectGroupAsync(int port, string secret, string group, string member, CancellationToken token) { Calls.Add("group-select");return Task.CompletedTask; }
        public Task VerifyRuleProvidersAsync(int port, string secret, IReadOnlyList<string> names, CancellationToken token) => Task.CompletedTask;
        public Task<int> DelayAsync(int port, string secret, string name, string url, int timeout, CancellationToken token) => Task.FromResult(1);
    }
    private sealed class Session(Action release) : IDisposable { public void Dispose() => release(); }
    private static SystemProxyCoordinator Coordinator(Proxy proxy, Journal journal) => new(proxy, journal, new(Guid.NewGuid(), 123, DateTimeOffset.UtcNow), _ => false);
    [Fact]
    public async Task FailedCaptureRecoveryCannotRemainStuckConnecting()
    {
        var control = new Control();
        await using var connection = new MihomoConnectionService(new Engine(), control, Coordinator(new Proxy(), new Journal()), () => new(), () => false);
        await connection.ConnectAsync(Request(mode: CaptureMode.LocalOnly), false, default);
        control.RejectListeners = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.SwitchAsync(Request("two", CaptureMode.LocalOnly), default));
        Assert.Equal(ConnectionPhase.Faulted, connection.Snapshot.Phase);Assert.Null(connection.Controller);
    }
    [Fact]
    public async Task BrokenLocalCaptureIsRecreatedBeforeApplyingServerSwitch()
    {
        var engine = new Engine();var control = new Control();var proxy = new Proxy();
        await using var connection = new MihomoConnectionService(engine, control, Coordinator(proxy, new Journal()), () => new(), () => false);
        await connection.ConnectAsync(Request(mode: CaptureMode.LocalOnly), false, default);
        control.ListenerFailures = 1;
        await connection.SwitchAsync(Request("two", CaptureMode.LocalOnly), default);
        Assert.Equal(ConnectionPhase.Connected, connection.Snapshot.Phase);Assert.Equal("two", connection.Snapshot.ActiveProfileId);
        Assert.Equal(2, engine.Starts);Assert.Equal(0, proxy.Writes);
    }
    [Fact]
    public async Task ServerSwitchWithoutActiveSessionFailsExplicitly()
    {
        await using var connection = new MihomoConnectionService(new Engine(), new Control(), Coordinator(new Proxy(), new Journal()), () => new(), () => false);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => connection.SwitchAsync(Request(), default));
        Assert.Contains("активная сессия", error.Message);
        Assert.Equal(ConnectionPhase.Disconnected, connection.Snapshot.Phase);
    }
    private static ConnectionRequest Request(string selected = "one", CaptureMode mode = CaptureMode.SystemProxy)
    {
        var data = JsonSerializer.SerializeToElement(new { type = "socks5", server = "127.0.0.1", port = 1080 });
        return new([new ProxyProfile("one", "sub", "First", data), new ProxyProfile("two", "sub", "Second", data)], selected, mode, false, true, false, [], []);
    }

    [Fact]
    public void JournalMustBeDurableBeforeTouchingWindows()
    {
        var proxy = new Proxy();
        var journal = new Journal { FailSave = true };
        var coordinator = Coordinator(proxy, journal);
        Assert.Throws<IOException>(() => coordinator.Acquire(17890, true));
        Assert.Equal(0, proxy.Writes);
    }

    [Fact]
    public void ExistingProxyRequiresConsentAndCanBeRestoredExactly()
    {
        var proxy = new Proxy(); var original = proxy.State;
        var coordinator = Coordinator(proxy, new Journal());
        Assert.Throws<InvalidOperationException>(() => coordinator.Acquire(17890, false));
        Assert.Equal(0, proxy.Writes);
        coordinator.Acquire(17890, true);
        Assert.True(coordinator.HasRecovery);
        Assert.True(coordinator.Restore());
        Assert.Equal(original, proxy.State);
    }

    [Fact]
    public void RestoreDoesNotOverwriteAnotherVpnSettings()
    {
        var proxy = new Proxy();
        var coordinator = Coordinator(proxy, new Journal());
        coordinator.Acquire(17890, true);
        var otherVpn = new SystemProxyState(3, "127.0.0.1:7777", "", "");
        proxy.State = otherVpn;
        Assert.False(coordinator.Restore());
        Assert.Equal(otherVpn, proxy.State);
        Assert.False(coordinator.HasRecovery);
    }

    [Fact]
    public void RecoveryCannotTakeOwnershipFromALiveInstance()
    {
        var proxy = new Proxy(); var journal = new Journal();
        var first = Coordinator(proxy, journal);
        first.Acquire(17890, true);
        var second = new SystemProxyCoordinator(proxy, journal, new(Guid.NewGuid(), 456, DateTimeOffset.UtcNow), _ => true);
        Assert.Throws<InvalidOperationException>(() => second.Restore());
        Assert.True(journal.Load().Value.Active is not null);
    }
    [Fact]
    public void StoppedAgentReleasesEvenAnAlreadyAdoptedLeaseBeforeStartupConnect()
    {
        var proxy = new Proxy { State = new(1, "", "", "") };var original = proxy.State;var journal = new Journal();
        var previous = Coordinator(proxy, journal);previous.Acquire(17890, true);
        var current = Coordinator(proxy, journal);
        Assert.True(current.PrepareForAgentSession(true, 17890));Assert.True(current.OwnsLease);
        Assert.False(current.PrepareForAgentSession(false, 17890));
        Assert.Equal(original, proxy.State);Assert.False(current.HasRecovery);
        current.Acquire(17890, false);Assert.True(current.OwnsCurrentSettings);
    }

    [Fact]
    public void LateAgentAttachmentAdoptsWithoutRewritingWindowsAndDoesNotClaimAnotherPort()
    {
        var proxy = new Proxy();var journal = new Journal();var previous = Coordinator(proxy, journal);
        previous.Acquire(17890, true);var writes = proxy.Writes;
        var current = Coordinator(proxy, journal);
        Assert.True(current.PrepareForAgentSession(true, 17890));Assert.Equal(writes, proxy.Writes);
        Assert.False(current.PrepareForAgentSession(true, 17889));
        var foreign = new SystemProxyState(3, "127.0.0.1:7777", "", "");proxy.State = foreign;
        Assert.False(current.PrepareForAgentSession(true, 17890));
        current.PrepareForAgentSession(false, 17890);Assert.Equal(foreign, proxy.State);
        Assert.Throws<InvalidOperationException>(() => current.Acquire(17890, false));
    }

    [Fact]
    public void ReattachingSurvivingAgentAdoptsOnlyDeadOwnersJournalWithoutChangingWindows()
    {
        var proxy = new Proxy();var original = proxy.State;var journal = new Journal();
        var first = Coordinator(proxy, journal);first.Acquire(17890, true);var writes = proxy.Writes;
        var live = new SystemProxyCoordinator(proxy, journal, new(Guid.NewGuid(), 456, DateTimeOffset.UtcNow), _ => true);
        Assert.True(live.HasLiveForeignOwner);
        Assert.False(live.AdoptOrphanedLease(17890));
        var second = Coordinator(proxy, journal);
        Assert.False(second.AdoptOrphanedLease(17889));Assert.True(second.AdoptOrphanedLease(17890));
        Assert.Equal(writes, proxy.Writes);Assert.True(second.OwnsLease);Assert.False(first.OwnsLease);
        second.Restore();Assert.Equal(original, proxy.State);
    }

    [Fact]
    public async Task ConnectionSelectsServerAndRestoresPreviousProxyOnDisconnect()
    {
        var proxy = new Proxy(); var original = proxy.State;
        var engine = new Engine(); var control = new Control();
        await using var connection = new MihomoConnectionService(engine, control, Coordinator(proxy, new()), () => new(), () => false);
        await connection.ConnectAsync(Request(), true, default);
        Assert.Equal(ConnectionPhase.Connected, connection.Snapshot.Phase);
        Assert.Equal("SOL-one", control.Selected);
        await connection.SwitchAsync(Request("two"), default);
        Assert.Equal(1, engine.Starts);
        Assert.Equal("two", connection.Snapshot.ActiveProfileId);
        await connection.DisconnectAsync();
        Assert.Equal(original, proxy.State);
    }

    [Fact]
    public async Task InvalidReplacementDoesNotStopWorkingSession()
    {
        var engine = new Engine(); var proxy = new Proxy();
        await using var connection = new MihomoConnectionService(engine, new Control(), Coordinator(proxy, new()), () => new(), () => false);
        await connection.ConnectAsync(Request(), true, default);
        engine.FailValidation = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.ConnectAsync(Request("two"), true, default));
        Assert.Equal(ConnectionPhase.Connected, connection.Snapshot.Phase);
        Assert.Equal("one", connection.Snapshot.ActiveProfileId);
        Assert.Equal(0, engine.Stops);
    }

    [Fact]
    public async Task TunRequiresElevationBeforeAnyNetworkOperation()
    {
        var engine = new Engine(); var proxy = new Proxy();
        await using var connection = new MihomoConnectionService(engine, new Control(), Coordinator(proxy, new()), () => new(), () => false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.ConnectAsync(Request(mode: CaptureMode.Tun), true, default));
        Assert.Equal(0, engine.Starts);
        Assert.Equal(0, proxy.Writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TunStartsOnlyAfterOutboundSelectionAndFailureStopsCapture(bool rejectTun)
    {
        var engine = new Engine();var proxy = new Proxy();var control = new Control { RejectTun = rejectTun };
        await using var connection = new MihomoConnectionService(engine, control, Coordinator(proxy, new()), () => new(), () => true, tunAvailable: () => true);
        if (rejectTun)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => connection.ConnectAsync(Request(mode: CaptureMode.Tun), false, default));
            Assert.Equal(ConnectionPhase.Faulted, connection.Snapshot.Phase);Assert.Equal(EnginePhase.Stopped, engine.Snapshot.Phase);
            Assert.Contains("tun-False", control.Calls);
        }
        else await connection.ConnectAsync(Request(mode: CaptureMode.Tun), false, default);
        Assert.Equal(new[] { "verify-False", "select", "tun-True", "verify-True" }, control.Calls.Take(4));
        using var config = JsonDocument.Parse(engine.StartedConfiguration!);
        Assert.False(config.RootElement.GetProperty("tun").GetProperty("enable").GetBoolean());
        Assert.Equal(0, proxy.Writes);
    }
    [Fact]
    public async Task ExplicitReconnectRestartsOwnedEngineAndKeepsOriginalPacForRestoration()
    {
        var proxy = new Proxy();var original = proxy.State;var engine = new Engine();
        await using var connection = new MihomoConnectionService(engine, new Control(), Coordinator(proxy, new()), () => new(), () => false);
        await connection.ConnectAsync(Request(), true, default);
        await connection.ReconnectAsync(Request(), default);
        Assert.Equal(2, engine.Starts);Assert.Equal(1, engine.Stops);
        await connection.DisconnectAsync();Assert.Equal(original, proxy.State);
    }

    [Fact]
    public async Task ProxyTunRoundtripUsesApiAndKeepsEngineAndOriginalProxyJournal()
    {
        var proxy = new Proxy();var original = proxy.State;var engine = new Engine();var control = new Control();
        await using var connection = new MihomoConnectionService(engine, control, Coordinator(proxy, new()), () => new(), () => true, tunAvailable: () => true);
        var request = Request();await connection.ConnectAsync(request, true, default);control.Calls.Clear();
        await connection.SwitchAsync(request with { Capture = CaptureMode.Tun }, default);
        Assert.Equal(original, proxy.State);Assert.Contains("tun-True", control.Calls);Assert.DoesNotContain("reload", control.Calls);
        await connection.SwitchAsync(request, default);
        Assert.Contains("tun-False", control.Calls);Assert.Equal(1, engine.Starts);Assert.Equal(0, engine.Stops);
        await connection.DisconnectAsync();Assert.Equal(original, proxy.State);
    }

    [Fact]
    public async Task FailedLiveReloadRollsBackWithoutRestartingWorkingEngine()
    {
        var engine = new Engine();var control = new Control();var proxy = new Proxy();
        await using var connection = new MihomoConnectionService(engine, control, Coordinator(proxy, new()), () => new(), () => false);
        await connection.ConnectAsync(Request(), true, default);var access = connection.Controller;
        control.ReloadFailures = 1;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => connection.SwitchAsync(Request() with { Global = true }, default));
        Assert.Contains("восстановлен", error.Message);Assert.Equal(2, control.Calls.Count(c => c == "reload"));
        Assert.Equal(ConnectionPhase.Connected, connection.Snapshot.Phase);Assert.Equal(access, connection.Controller);Assert.Equal(1, engine.Starts);Assert.Equal(0, engine.Stops);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task FailedSelectionRestoresPreviousTargetOrStopsUnconfirmedSession(int failures)
    {
        var engine = new Engine();var control = new Control();var proxy = new Proxy();var original = proxy.State;
        await using var connection = new MihomoConnectionService(engine, control, Coordinator(proxy, new()), () => new(), () => false);
        await connection.ConnectAsync(Request(), true, default);control.SelectFailures = failures;
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.SwitchAsync(Request("two"), default));
        Assert.Equal(1, engine.Starts);
        if (failures == 1)
        {
            Assert.Equal(ConnectionPhase.Connected, connection.Snapshot.Phase);Assert.Equal("one", connection.Snapshot.ActiveProfileId);
            Assert.Equal("SOL-one", control.Selected);Assert.Equal(0, engine.Stops);
        }
        else
        {
            Assert.Equal(ConnectionPhase.Faulted, connection.Snapshot.Phase);Assert.Equal(1, engine.Stops);Assert.Equal(original, proxy.State);
        }
    }
    [Fact]
    public async Task ControllerReadinessAloneCannotApplyWindowsProxyOrReportConnected()
    {
        var proxy = new Proxy();var engine = new Engine();var control = new Control { RejectListeners = true };
        await using var connection = new MihomoConnectionService(engine, control, Coordinator(proxy, new()), () => new(), () => false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.ConnectAsync(Request(), true, default));
        Assert.Equal(ConnectionPhase.Faulted, connection.Snapshot.Phase);Assert.Equal(0, proxy.Writes);
        Assert.Equal(EnginePhase.Stopped, engine.Snapshot.Phase);
    }
    [Fact]
    public async Task ReconfigurationCannotOverwriteNewForeignProxyOrStopWorkingEngine()
    {
        var proxy = new Proxy();var engine = new Engine();
        await using var connection = new MihomoConnectionService(engine, new Control(), Coordinator(proxy, new()), () => new(), () => false);
        await connection.ConnectAsync(Request(), true, default);
        var foreign = new SystemProxyState(3, "127.0.0.1:7777", "", "");proxy.State = foreign;
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.SwitchAsync(Request() with { Global = true }, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.ReconnectAsync(Request(), default));
        Assert.Equal(0, engine.Stops);Assert.Equal(foreign, proxy.State);
        Assert.Equal(ConnectionPhase.Connected, connection.Snapshot.Phase);
    }
    [Fact]
    public async Task SwitchingFromTunDoesNotImplicitlyAuthorizeReplacingExistingPac()
    {
        var proxy = new Proxy();var original = proxy.State;var engine = new Engine();
        await using var connection = new MihomoConnectionService(engine, new Control(), Coordinator(proxy, new()), () => new(), () => true, tunAvailable: () => true);
        await connection.ConnectAsync(Request(mode: CaptureMode.Tun), false, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.SwitchAsync(Request(mode: CaptureMode.SystemProxy), default));
        Assert.Equal(0, proxy.Writes);Assert.Equal(0, engine.Stops);Assert.Equal(original, proxy.State);
    }
    [Fact]
    public async Task SessionLeaseSurvivesInvalidReplacementAndIsReleasedOnDisconnect()
    {
        var proxy = new Proxy();var engine = new Engine();var held = false;var acquisitions = 0;
        IDisposable Acquire()
        {
            Assert.False(held);held = true;acquisitions++;
            return new Session(() => held = false);
        }
        await using var connection = new MihomoConnectionService(engine, new Control(), Coordinator(proxy, new()), () => new(), () => false, acquireNetworkSession: Acquire);
        engine.FailValidation = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.ConnectAsync(Request(), true, default));Assert.False(held);
        engine.FailValidation = false;
        await connection.ConnectAsync(Request(), true, default);Assert.True(held);
        engine.FailValidation = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.ReconnectAsync(Request(), default));Assert.True(held);
        engine.FailValidation = false;
        await connection.ReconnectAsync(Request(), default);Assert.True(held);Assert.Equal(2, acquisitions);
        await connection.DisconnectAsync();Assert.False(held);
    }
    [Fact]
    public async Task ExistingForeignTunAdapterIsRejectedBeforeEngineStart()
    {
        var proxy = new Proxy();var engine = new Engine();
        await using var connection = new MihomoConnectionService(engine, new Control(), Coordinator(proxy, new()), () => new(), () => true, tunAvailable: () => false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.ConnectAsync(Request(mode: CaptureMode.Tun), false, default));
        Assert.Equal(0, engine.Starts);Assert.Equal(0, proxy.Writes);
    }
}
