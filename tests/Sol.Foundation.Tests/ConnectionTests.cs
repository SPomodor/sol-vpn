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
        public EngineSnapshot Snapshot { get; private set; } = new(EnginePhase.Stopped);
        public event Action<EngineSnapshot>? Changed;
        public IReadOnlyList<string> RecentLogs => [];
        public Task ValidateAsync(string configuration, string secret, CancellationToken token)
        { if (FailValidation) throw new InvalidOperationException("invalid configuration"); return Task.CompletedTask; }
        public Task StartAsync(string configuration, int port, string secret, CancellationToken token)
        { Starts++; Snapshot = new(EnginePhase.Running); Changed?.Invoke(Snapshot); return Task.CompletedTask; }
        public Task StopAsync(CancellationToken token = default)
        { Stops++; Snapshot = new(EnginePhase.Stopped); Changed?.Invoke(Snapshot); return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private sealed class Control : IMihomoControl
    {
        public string? Selected;
        public Task SelectAsync(int port, string secret, string name, CancellationToken token) { Selected = name; return Task.CompletedTask; }
        public Task SetTunAsync(int port, string secret, bool enabled, CancellationToken token) => Task.CompletedTask;
        public Task<int> DelayAsync(int port, string secret, string name, string url, int timeout, CancellationToken token) => Task.FromResult(1);
    }
    private static SystemProxyCoordinator Coordinator(Proxy proxy, Journal journal) => new(proxy, journal, new(Guid.NewGuid(), 123, DateTimeOffset.UtcNow), _ => false);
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
}
