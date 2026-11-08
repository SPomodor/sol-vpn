using Sol.Core.Diagnostics;
using Sol.Core.Profiles;
using Sol.Core.Routing;
using Sol.Core.Settings;
using Sol.Core.Zapret;
using Sol.Infrastructure.Profiles;
using Sol.Presentation;

namespace Sol.Foundation.Tests;

public sealed partial class PresentationTests
{
    private sealed class TelegramStub : ITelegramProxy
    {
        public bool IsRunning { get; private set; }
        public int Starts;
        public int Port => 1443;public string SecretHex => new('a', 32);public string ProxyLink => "tg://proxy";public string? StartError => null;
        public event Action? StateChanged;
        public event Action<string>? LogLine { add { } remove { } }
        public void Configure(int port, string? secret) { }
        public bool Start() { Starts++;IsRunning = true;StateChanged?.Invoke();return true; }
        public void Stop() { IsRunning = false;StateChanged?.Invoke(); }
        public Task<string> CheckAsync(bool media, CancellationToken token) => Task.FromResult("test");
        public void Dispose() { }
    }
    private sealed class ZapretStub : IZapretService
    {
        public ZapretSnapshot Snapshot { get; private set; } = new();public bool NeedsRecovery => false;public int Starts;
        public ZapretRequest? Request;
        public IReadOnlyList<Sol.Core.Zapret.ZapretPreset> Presets => [new("test", "Test", "Test")];
        public event Action<ZapretSnapshot>? Changed;
        public event Action<string>? Log { add { } remove { } }public event Action? CatalogChanged { add { } remove { } }
        public Task StartAsync(ZapretRequest request, CancellationToken token) { Starts++;Request = request;Snapshot = new(true, "test");Changed?.Invoke(Snapshot);return Task.CompletedTask; }
        public Task StopAsync() { Snapshot = new();Changed?.Invoke(Snapshot);return Task.CompletedTask; }
        public Task RecoverAsync() => StopAsync();public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public string[] GetArguments(string id) => [];
        public Task<CatalogUpdate> UpdateCatalogAsync(string source, CancellationToken token) => throw new NotSupportedException();
        public Task ClearAllStrategiesAsync(CancellationToken token) => Task.CompletedTask;
        public void RestoreBundledStrategies() { }
        public string SaveArguments(string id, string text) => id;public string Compose(string a, string b) => a;public bool CanCompose(string id) => false;
        public Task<HostProbeResult[]> ProbeAsync(ProbeScope scope, bool fast, IProgress<HostProbeResult>? progress, CancellationToken token) => Task.FromResult<HostProbeResult[]>([]);
        public Task<StrategyResult[]> AutoCheckAsync(string[] ids, ZapretRequest request, ProbeScope scope, bool fast, Action<string> status, Action<StrategyResult> completed, CancellationToken token) => Task.FromResult<StrategyResult[]>([]);
    }
    [Fact]
    public async Task TelegramPolicyIsTemporaryCaseInsensitiveAndNeverChangesSavedRules()
    {
        var catalog = new ProfileCatalog(new ProtectedProfileCatalogStore(_directory), new ProxyImporter(), new Source());
        var rules = new RuleBook(new ProtectedRoutingStore(_directory), new RuleDocumentCodec());
        var telegram = new TelegramStub();var zapret = new ZapretStub();var connection = new Connection();var preferences = new UserPreferences();
        using var model = new ShellViewModel(false);
        model.AttachLive(catalog, rules, connection, new Probe(), action => action(), (_, _) => { }, () => preferences, value => preferences = value, telegram: telegram, zapret: zapret);
        await model.ImportAsync("socks5://127.0.0.1:9001#Test", "Test");
        rules.SaveRule(new("upper", RouteKind.Process, "TELEGRAM.EXE", RouteAction.Proxy));
        rules.SaveRule(new("lower", RouteKind.Domain, "telegram.org", RouteAction.Proxy));
        rules.SaveRule(new("disabled", RouteKind.Process, "Telegram.exe", RouteAction.Proxy, Enabled: false));
        rules.SaveRule(new("other", RouteKind.Domain, "example.org", RouteAction.Proxy));
        await model.RestoreTelegramAsync();await model.RestoreVpnAsync();
        Assert.True(connection.LastRequest!.Rules.Single(rule => rule.Id == "upper").Enabled);
        model.SuspendTelegramRules = true;
        await model.RestoreZapretAsync();
        Assert.False(connection.LastRequest!.Rules.Single(rule => rule.Id == "upper").Enabled);
        Assert.False(zapret.Request!.Rules.Single(rule => rule.Id == "lower").Enabled);
        Assert.True(connection.LastRequest.Rules.Single(rule => rule.Id == "other").Enabled);
        Assert.True(rules.State.Rules.Single(rule => rule.Id == "upper").Enabled);
        Assert.True(model.Rules.Single(rule => rule.Id == "upper").TemporarilyDisabled);
        model.SuspendTelegramRules = false;
        Assert.True(connection.LastRequest.Rules.Single(rule => rule.Id == "upper").Enabled);
        model.SuspendTelegramRules = true;
        model.ToggleTelegramCommand.Execute(null);await model.ToggleTelegramCommand.Execution;
        Assert.True(connection.LastRequest.Rules.Single(rule => rule.Id == "upper").Enabled);
        Assert.False(connection.LastRequest.Rules.Single(rule => rule.Id == "disabled").Enabled);
    }
    [Fact]
    public async Task ComponentRestoreIsIdempotentAndShutdownKeepsRememberedIntent()
    {
        var catalog = new ProfileCatalog(new ProtectedProfileCatalogStore(_directory), new ProxyImporter(), new Source());
        var rules = new RuleBook(new ProtectedRoutingStore(_directory), new RuleDocumentCodec());
        var telegram = new TelegramStub();var zapret = new ZapretStub();var preferences = new UserPreferences();
        using var model = new ShellViewModel(false);
        model.AttachLive(catalog, rules, new Connection(), new Probe(), action => action(), (_, _) => { }, () => preferences, value => preferences = value, telegram: telegram, zapret: zapret);
        await model.ImportAsync("socks5://127.0.0.1:9001#Test", "Test");
        var rememberTelegram = false;var rememberZapret = false;
        model.RememberTelegramState = value => rememberTelegram = value;model.RememberZapretState = value => rememberZapret = value;
        await model.RestoreTelegramAsync();await model.RestoreTelegramAsync();await model.RestoreZapretAsync();await model.RestoreZapretAsync();
        Assert.Equal(1, telegram.Starts);Assert.Equal(1, zapret.Starts);Assert.True(rememberTelegram);Assert.True(rememberZapret);
        await model.ShutdownAsync();Assert.True(rememberTelegram);Assert.True(rememberZapret);
        await model.RestoreTelegramAsync();await model.RestoreZapretAsync();
        model.ToggleTelegramCommand.Execute(null);await model.ToggleTelegramCommand.Execution;
        model.ZapretCommand.Execute(null);await model.ZapretCommand.Execution;
        Assert.False(rememberTelegram);Assert.False(rememberZapret);
    }
}


