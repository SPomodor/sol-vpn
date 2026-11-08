using Sol.Core.Connections;
using Sol.Core.Diagnostics;
using Sol.Core.Profiles;
using Sol.Core.Routing;
using Sol.Core.Settings;
using Sol.Infrastructure.Profiles;
using Sol.Presentation;

namespace Sol.Foundation.Tests;

public sealed partial class PresentationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SOL.Presentation.Tests", Guid.NewGuid().ToString("N"));
    private sealed class Source : ISubscriptionSource
    {
        public Task<SubscriptionContent> FetchAsync(Uri url, CancellationToken token) => throw new InvalidOperationException("Offline test source.");
    }
    private sealed class RemoteSource : ISubscriptionSource
    {
        public int Calls;
        public Task<SubscriptionContent> FetchAsync(Uri url, CancellationToken token)
            => Task.FromResult(new SubscriptionContent("socks5://127.0.0.1:9#Server " + ++Calls, null, "Automatic title"));
    }
    private sealed class Probe : ILatencyProbe
    {
        public Task ProbeAsync(IReadOnlyList<ProxyProfile> profiles, ServerPingMode mode, string url, int timeoutMs, IProgress<ProfileLatency> progress, CancellationToken token) => Task.CompletedTask;
        public Task<bool> CheckHttpsAsync(CancellationToken token) => Task.FromResult(false);
    }
    private sealed class Connection : IConnectionService
    {
        public IReadOnlyList<ProxyRuntime> Runtime = [];
        public Func<Task<IReadOnlyList<ProxyRuntime>>>? RuntimeRead;
        public Task<IReadOnlyList<ProxyRuntime>> ReadProxyRuntimeAsync(CancellationToken token) => RuntimeRead?.Invoke() ?? Task.FromResult(Runtime);
        public ConnectionSnapshot Snapshot { get; private set; } = new(ConnectionPhase.Disconnected);
        public event Action<ConnectionSnapshot>? Changed;
        public bool HasProxyConflict => false;
        public bool HasProxyRecovery => false;
        public ControllerAccess? Controller => null;
        public IReadOnlyList<string> RecentLogs { get; set; } = [];
        public Func<ConnectionRequest, Task>? SwitchHandler;
        public int Disconnects;
        public ConnectionRequest? LastRequest;
        public int Requests;
        public bool LastProxyApproval;
        public Task ConnectAsync(ConnectionRequest request, bool approved, CancellationToken token)
        { LastProxyApproval = approved;LastRequest = request;Requests++;Snapshot = new(ConnectionPhase.Connected, request.SelectedId, request.Profiles.First(p => p.Id == request.SelectedId).Name);Changed?.Invoke(Snapshot);return Task.CompletedTask; }
        public Task SwitchAsync(ConnectionRequest request, CancellationToken token) => SwitchHandler?.Invoke(request) ?? ConnectAsync(request, false, token);
        public Task ReconnectAsync(ConnectionRequest request, CancellationToken token) => ConnectAsync(request, false, token);
        public Task DisconnectAsync(CancellationToken token = default)
        { Disconnects++;Snapshot = new(ConnectionPhase.Disconnected);Changed?.Invoke(Snapshot);return Task.CompletedTask; }
        public Task RestoreAsync(CancellationToken token = default) => DisconnectAsync(token);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task RememberedVpnSurvivesShutdownAndRestoreDoesNotGrantProxyReplacement()
    {
        var catalog = new ProfileCatalog(new ProtectedProfileCatalogStore(_directory), new ProxyImporter(), new Source());
        var rules = new RuleBook(new ProtectedRoutingStore(_directory), new RuleDocumentCodec());
        var connection = new Connection();
        using var model = new ShellViewModel(false);
        model.AttachLive(catalog, rules, connection, new Probe(), action => action(), (_, _) => { });
        await model.ImportAsync("socks5://127.0.0.1:9001#Test", "Test");
        var remembered = false;model.RememberVpnState = value => remembered = value;
        model.ConnectCommand.Execute(null);await model.ConnectCommand.Execution;
        Assert.True(remembered);
        await model.ShutdownAsync();Assert.True(remembered);Assert.False(model.Connected);
        await model.RestoreVpnAsync();Assert.True(model.Connected);Assert.False(connection.LastProxyApproval);
        var requests = connection.Requests;await model.RestoreVpnAsync();Assert.Equal(requests, connection.Requests);
        model.ConnectCommand.Execute(null);await model.ConnectCommand.Execution;
        Assert.False(remembered);Assert.False(model.Connected);
    }
    private sealed class BrokenCachedGeo : IGeoDataCatalog
    {
        public int Reads;
        public Task<IReadOnlyList<string>?> GetCachedTagsAsync(bool ip, CancellationToken token)
        { Reads++;throw new IOException("broken cache"); }
        public Task<IReadOnlyList<string>> GetTagsAsync(bool ip, bool update, CancellationToken token) => throw new Exception("Export must not download");
        public Task<IReadOnlyList<GeoDomainEntry>> GetDomainsAsync(string tag, CancellationToken token) => throw new Exception("Export must not resolve domains");
    }

    [Fact]
    public async Task DiagnosticExportKeepsEngineLogsWhenGeoCacheIsBrokenWithoutNetworkChanges()
    {
        var catalog = new ProfileCatalog(new ProtectedProfileCatalogStore(_directory), new ProxyImporter(), new Source());
        var rules = new RuleBook(new ProtectedRoutingStore(_directory), new RuleDocumentCodec());
        var connection = new Connection { RecentLogs = ["engine-only marker"] };
        var geo = new BrokenCachedGeo();
        using var model = new ShellViewModel(false);
        model.AttachLive(catalog, rules, connection, new Probe(), a => a(), (_, _) => { }, geo: geo);
        var report = await model.BuildDiagnosticsReportAsync();
        Assert.Contains("engine-only marker", report);Assert.Contains("broken cache", report);
        Assert.Equal(2, geo.Reads);Assert.Equal(0, connection.Requests);Assert.Equal(0, connection.Disconnects);
    }

    [Fact]
    public async Task ExistingRuleUsesItsOwnSourceAndMergedDuplicateNamesAreDistinguished()
    {
        var catalog = new ProfileCatalog(new ProtectedProfileCatalogStore(_directory), new ProxyImporter(), new Source());
        var rules = new RuleBook(new ProtectedRoutingStore(_directory), new RuleDocumentCodec());
        using var model = new ShellViewModel(false);
        model.AttachLive(catalog, rules, new Connection(), new Probe(), a => a(), (_, _) => { });
        const string configuration = "proxies:\n- {name: Server, type: socks5, server: 127.0.0.1, port: 10001}\nproxy-groups:\n- {name: PROXY, type: select, proxies: [Server]}\nrules:\n- DOMAIN-SUFFIX,source.example,PROXY";
        await model.ImportAsync(configuration, "Alpha");var first = catalog.State.Subscriptions.Single().Id;
        var firstGroup = catalog.State.Groups.Single();var firstRule = rules.State.Rules.Single();
        await model.ImportAsync(configuration.Replace("10001", "10002"), "Beta");var second = model.SelectedSubscriptionId;
        var secondGroup = catalog.State.Groups.Single(g => g.SubscriptionId == second);
        var editable = model.GetEditableRule(firstRule.Id)!;Assert.Equal(first, editable.SubscriptionId);
        var choices = model.RuleTargetChoices(editable.Direction, editable.SubscriptionId);
        Assert.Equal("group:" + firstGroup.Id, Assert.Single(choices, c => c.Label == "PROXY").Value);
        Assert.DoesNotContain(choices, c => c.Value == "group:" + secondGroup.Id);
        Assert.Equal(firstGroup.Id, model.DefaultRuleTarget(editable.SubscriptionId));
        Assert.Equal("group:" + secondGroup.Id, Assert.Single(model.RuleTargetChoices(), c => c.Label == "PROXY").Value);
        Assert.Single(model.RuleTargetChoices(editable.Direction), c => c.Label == "PROXY");
        model.MergeSubscriptions = true;
        choices = model.RuleTargetChoices(editable.Direction, editable.SubscriptionId);
        Assert.Contains(choices, c => c.Label == "PROXY · Alpha" && c.Value == "group:" + firstGroup.Id);
        Assert.Contains(choices, c => c.Label == "PROXY · Beta" && c.Value == "group:" + secondGroup.Id);
        Assert.Equal(choices.Length, choices.Select(c => c.Label).Distinct().Count());
        model.MergeSubscriptions = false;
        var crossSource = model.RuleTargetChoices("group:" + secondGroup.Id, first);
        Assert.Contains(crossSource, c => c.Label == "PROXY · Beta" && c.Value == "group:" + secondGroup.Id);
        rules.SaveRule(new("legacy", RouteKind.Domain, "legacy.example", RouteAction.Proxy, UseZapret: true));
        rules.SaveRule(new("explicit", RouteKind.Domain, "explicit.example", RouteAction.Group, TargetId: firstGroup.Id, UseZapret: true));
        Assert.Equal("PROXY / ZAPRET", model.Rules.Single(r => r.Id == "legacy").Direction);
        Assert.Equal("PROXY / ZAPRET", model.Rules.Single(r => r.Id == "explicit").Direction);
        Assert.Equal(RouteAction.Proxy, rules.State.Rules.Single(r => r.Id == "legacy").Action);
        Assert.Equal(firstGroup.Id, rules.State.Rules.Single(r => r.Id == "explicit").TargetId);
    }

    [Fact]
    public async Task ProxyIsPrimaryWithoutActivationButtonAndRulesCanTargetServersWithZapret()
    {
        var catalog = new ProfileCatalog(new ProtectedProfileCatalogStore(_directory), new ProxyImporter(), new Source());
        var rules = new RuleBook(new ProtectedRoutingStore(_directory), new RuleDocumentCodec());
        var connection = new Connection();using var model = new ShellViewModel(false);
        model.AttachLive(catalog, rules, connection, new Probe(), a => a(), (_, _) => { });
        await model.ImportAsync("""
            proxies:
            - {name: One, type: socks5, server: 127.0.0.1, port: 10001}
            - {name: Two, type: socks5, server: 127.0.0.1, port: 10002}
            proxy-groups:
            - {name: SUB, type: select, proxies: [One, Two]}
            - {name: PROXY, type: select, proxies: [SUB, Two]}
            """, "Configuration");
        var primary = catalog.State.Groups.Single(g => g.Name == "PROXY");var sub = catalog.State.Groups.Single(g => g.Name == "SUB");
        Assert.Equal(primary.Id, model.SelectedGroupId);
        var targets = model.RuleTargetChoices();
        Assert.Equal(new[] { primary.Name, sub.Name, "DIRECT", "ZAPRET", "BLOCK", "One", "Two" }, targets.Select(t => t.Label));
        Assert.All(targets.Take(5), target => Assert.True(target.Emphasized));Assert.All(targets.Skip(5), target => Assert.False(target.Emphasized));
        Assert.DoesNotContain(targets, target => target.Value == "vpn" || target.Label.StartsWith("Группа:") || target.Label.StartsWith("Сервер:"));
        model.ConnectCommand.Execute(null);await model.ConnectCommand.Execution;
        Assert.Equal(primary.Id, connection.LastRequest!.SelectedGroupId);
        await model.ChooseGroupMemberAsync(sub.Id, sub.Members[1]);
        Assert.Equal(primary.Id, connection.LastRequest!.SelectedGroupId);
        var server = catalog.State.Profiles.Single(p => p.Name == "Two");
        Assert.Contains(model.GroupRuleActions(), choice => choice.Value == "group:" + server.Id && choice.Label == server.Name && !choice.Emphasized);
        Assert.DoesNotContain(new RuleEditorModel(null).ActionChoices, choice => choice.Value == "vpn-zapret" || choice.Label == "AUTO");
        model.SaveSingleConditionRule(null, RuleValueKind.Domain, "server.example", "group:" + server.Id, useZapret: true);
        var saved = Assert.Single(rules.State.Rules);var editable = model.GetEditableRule(saved.Id)!;
        Assert.Equal(server.Id, saved.TargetId);Assert.True(editable.UseZapret);Assert.Equal("group:" + server.Id, editable.Direction);
        Assert.True(model.TargetUsesZapret(server.Id));Assert.True(model.Rules.Single().UseZapret);
        model.Rules.Single().Toggle.Execute(null);Assert.False(model.TargetUsesZapret(server.Id));model.Rules.Single().Toggle.Execute(null);
        Assert.Equal("Two / ZAPRET", model.Rules.Single().Direction);
        rules.SaveRule(new("legacy", RouteKind.Domain, "legacy.example", RouteAction.Auto));
        var legacy = model.GetEditableRule("legacy")!;Assert.Equal("vpn", legacy.Direction);Assert.True(legacy.UseZapret);
        model.SaveSingleConditionRule(legacy.Id, RuleValueKind.Domain, "legacy.example", legacy.Direction, useZapret: legacy.UseZapret);
        Assert.Equal(RouteAction.Proxy, rules.State.Rules.Single(r => r.Id == "legacy").Action);Assert.True(rules.State.Rules.Single(r => r.Id == "legacy").UseZapret);
        await model.ImportAsync("proxies:\n- {name: Auto server, type: socks5, server: 127.0.0.1, port: 10003}\nproxy-groups:\n- {name: PROXY, type: url-test, proxies: [Auto server]}", "Automatic source");
        Assert.Equal(primary.Id, model.SelectedGroupId); // browsing does not switch the running source
        model.ReconnectCommand.Execute(null);await model.ReconnectCommand.Execution;
        var automatic = catalog.State.Groups.Single(g => g.Kind == ProxyGroupKind.UrlTest);
        Assert.Equal(automatic.Id, connection.LastRequest!.SelectedGroupId);Assert.Equal(automatic.SubscriptionId, Assert.Single(connection.LastRequest.Profiles).SubscriptionId);
        model.MergeSubscriptions = true;
        await model.ChooseGroupMemberAsync(sub.Id, sub.Members[0]);
        Assert.Equal(automatic.Id, connection.LastRequest!.SelectedGroupId); // a secondary group used by rules does not replace the main exit
    }

    [Fact]
    public async Task SourceBrowserIsSeparateFromLiveSelectionAndMergePreferenceSurvivesRestart()
    {
        var catalog = new ProfileCatalog(new ProtectedProfileCatalogStore(_directory), new ProxyImporter(), new Source());
        var rules = new RuleBook(new ProtectedRoutingStore(_directory), new RuleDocumentCodec());
        var connection = new Connection();var preferences = new UserPreferences();
        using var model = new ShellViewModel(false);
        model.AttachLive(catalog, rules, connection, new Probe(), a => a(), (_, _) => { }, () => preferences, value => preferences = value);
        await model.ImportAsync("socks5://127.0.0.1:10001#First", "First file");var first = model.SelectedSubscriptionId;
        await model.ImportAsync("socks5://127.0.0.1:10002#Second", "Second file");var second = model.SelectedSubscriptionId;
        Assert.NotEqual(first, second);Assert.False(model.MergeSubscriptions);
        Assert.Equal("Second", Assert.Single(model.ScopedProfiles).Name);
        model.ConnectCommand.Execute(null);await model.ConnectCommand.Execution;
        Assert.Equal(second, Assert.Single(connection.LastRequest!.Profiles).SubscriptionId);
        var requests = connection.Requests;
        model.SelectedSubscriptionId = first;model.SelectedSubscriptionId = second;
        Assert.Equal(requests, connection.Requests); // browsing never changes an active connection
        model.ChooseCommand.Execute(model.ScopedProfiles.Single());await model.ChooseCommand.Execution;
        Assert.Equal(second, Assert.Single(connection.LastRequest!.Profiles).SubscriptionId);
        model.MergeSubscriptions = true;
        Assert.Equal(2, model.ScopedProfiles.Length);Assert.Equal(2, connection.LastRequest!.Profiles.Count);
        Assert.True(preferences.MergeSubscriptions);Assert.Equal(second, preferences.SelectedSubscriptionId);
        using (var restored = new ShellViewModel(false))
        {
            restored.AttachLive(catalog, rules, new Connection(), new Probe(), a => a(), (_, _) => { }, () => preferences);
            Assert.True(restored.MergeSubscriptions);Assert.Equal(second, restored.SelectedSubscriptionId);
        }
        model.MergeSubscriptions = false;
        Assert.Equal(second, Assert.Single(connection.LastRequest!.Profiles).SubscriptionId);
        Assert.Equal(second, Assert.Single(model.ScopedProfiles).SubscriptionId);
    }

    [Fact]
    public async Task AsyncCommandRejectsDuplicateInvocationAndObservesErrors()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;Exception? reported = null;
        var command = Command.FromAsync(async _ => { calls++;await completion.Task;throw new InvalidOperationException("expected"); }, error => reported = error);
        command.Execute(null);command.Execute(null);
        Assert.Equal(1, calls);
        Assert.False(command.CanExecute(null));
        completion.SetResult();
        await command.Execution;
        Assert.NotNull(reported);
        Assert.True(command.CanExecute(null));
    }

    [Fact]
    public async Task NormalShellUsesRealCatalogAndAuthoritativeRulesWithoutDemoSeeds()
    {
        var profiles = new ProfileCatalog(new ProtectedProfileCatalogStore(_directory), new ProxyImporter(), new Source());
        var rules = new RuleBook(new ProtectedRoutingStore(_directory), new RuleDocumentCodec());
        using var model = new ShellViewModel(demo: false);
        model.AttachLive(profiles, rules, new Connection(), new Probe(), action => action(), (_, _) => { });
        Assert.Empty(model.Profiles);
        Assert.Empty(model.Presets);
        Assert.False(model.ZapretCommand.CanExecute(null));
        Assert.False(model.ToggleTelegramCommand.CanExecute(null));
        await model.ImportAsync("socks5://127.0.0.1:9#Local test", "Local test");
        var profile = Assert.Single(model.Profiles);
        model.FavoriteCommand.Execute(profile);
        await model.FavoriteCommand.Execution;
        Assert.Contains(profile.Id, profiles.State.Favorites);
        model.SaveSingleConditionRule(null, RuleValueKind.Domain, "example.org", "block");
        Assert.Equal(RouteAction.Reject, Assert.Single(rules.State.Rules).Action);
        model.Rules[0].Toggle.Execute(null);
        Assert.False(Assert.Single(rules.State.Rules).Enabled);
        var yaml = model.ExportRulesYaml();
        model.SaveRulesYaml(yaml, yaml, model.RulesRevision);
        Assert.False(Assert.Single(model.Rules).Enabled);
        model.ConnectCommand.Execute(null);
        await model.ConnectCommand.Execution;
        Assert.True(model.Connected);
        Assert.Equal("Local test", model.SelectedName);
        await model.ShutdownAsync();
        Assert.False(model.Connected);
    }

    [Fact]
    public async Task RuleChangesDuringReconfigurationAreAppliedAfterInFlightRequest()
    {
        var profiles = new ProfileCatalog(new ProtectedProfileCatalogStore(_directory), new ProxyImporter(), new Source());
        var rules = new RuleBook(new ProtectedRoutingStore(_directory), new RuleDocumentCodec());
        var connection = new Connection();
        using var model = new ShellViewModel(false);
        model.AttachLive(profiles, rules, connection, new Probe(), action => action(), (_, _) => { });
        await model.ImportAsync("socks5://127.0.0.1:9#local", "test");
        model.ConnectCommand.Execute(null);await model.ConnectCommand.Execution;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var latest = new TaskCompletionSource<ConnectionRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        connection.SwitchHandler = async request =>
        {
            if (++calls == 1) await release.Task;
            else latest.TrySetResult(request);
        };
        rules.SaveRule(new("one", RouteKind.Domain, "one.example", RouteAction.Direct));
        Assert.Equal(1, calls);
        rules.SaveRule(new("two", RouteKind.Domain, "two.example", RouteAction.Reject));
        release.SetResult();
        var applied = await latest.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(2, calls);Assert.Equal(2, applied.Rules.Count);
    }

    [Fact]
    public async Task RealZapretCatalogAttachesAndPersistsChoicesWithoutStartingDriver()
    {
        var profiles = new ProfileCatalog(new ProtectedProfileCatalogStore(_directory), new ProxyImporter(), new Source());
        var rules = new RuleBook(new ProtectedRoutingStore(_directory), new RuleDocumentCodec());
        var settings = new Sol.Infrastructure.Settings.ProtectedPreferencesStore(_directory);
        var snapshot = settings.Load();
        using var geo = new Sol.Infrastructure.Geo.GeoDataCatalog(Path.Combine(_directory, "geo"));
        await using var zapret = new Sol.Infrastructure.Zapret.ZapretService("does-not-exist", Path.Combine(_directory, "zapret"), geo, () => false);
        using var model = new ShellViewModel(false);
        model.AttachLive(profiles, rules, new Connection(), new Probe(), action => action(), (_, _) => { },
            () => snapshot.Value, value => snapshot = settings.Save(value, snapshot.Revision), zapret: zapret);
        Assert.True(model.Presets.Count > 60);Assert.True(model.CanEditZapret);
        model.FavoriteZapretCommand.Execute(model.SelectedZapretPreset.Id);await model.FavoriteZapretCommand.Execution;
        Assert.Contains(model.SelectedZapretPreset.Id, settings.Load().Value.ZapretFavorites);
        model.SaveStrategyArguments(model.StrategyText);
        Assert.StartsWith("generated.sol.", model.SelectedZapretPreset.Id);
        Assert.Equal(model.SelectedZapretPreset.Id, settings.Load().Value.ZapretPresetId);
        model.ZapretCommand.Execute(null);await model.ZapretCommand.Execution;
        Assert.False(model.ZapretEnabled);Assert.Contains("администратора", model.Message);
        Assert.False(Directory.Exists(Path.Combine(_directory, "zapret", "runtime")));
    }

    [Fact]
    public async Task FullStrategyClearResetsSelectionFavoritesResultsAndAutomaticCatalogUpdates()
    {
        var profiles = new ProfileCatalog(new ProtectedProfileCatalogStore(_directory), new ProxyImporter(), new Source());
        var rules = new RuleBook(new ProtectedRoutingStore(_directory), new RuleDocumentCodec());
        var preferences = new Sol.Core.Settings.UserPreferences { AutoUpdateFlowsealCatalog = true, AutoUpdateAsterlikeCatalog = true, AutoUpdateNoobCatalog = true };
        using var geo = new Sol.Infrastructure.Geo.GeoDataCatalog(Path.Combine(_directory, "geo"));
        await using var service = new Sol.Infrastructure.Zapret.ZapretService("not-used", Path.Combine(_directory, "zapret"), geo, () => false);
        using var model = new ShellViewModel(false);
        model.AttachLive(profiles, rules, new Connection(), new Probe(), action => action(), (_, _) => { }, () => preferences, value => preferences = value, zapret: service);
        model.SaveStrategyArguments(model.StrategyText);var generated = model.SelectedZapretPreset.Id;
        model.FavoriteZapretCommand.Execute(generated);await model.FavoriteZapretCommand.Execution;
        model.Scores.Add(new(generated, "Old result", "Old"));
        model.ClearZapretCatalogCommand.Execute(null);await model.ClearZapretCatalogCommand.Execution;
        Assert.Empty(model.Presets);Assert.Empty(service.Presets);Assert.Empty(model.Scores);Assert.Empty(model.ZapretFavoriteIds);
        Assert.Equal("none", model.SelectedZapretPreset.Id);Assert.Equal("none", preferences.ZapretPresetId);Assert.Equal("", preferences.ZapretFavorites);
        Assert.False(preferences.AutoUpdateFlowsealCatalog);Assert.False(preferences.AutoUpdateAsterlikeCatalog);Assert.False(preferences.AutoUpdateNoobCatalog);
        Assert.False(model.ZapretCommand.CanExecute(null));Assert.False(model.CanEditStrategyArguments);
        model.RestoreZapretCatalogCommand.Execute(null);await model.RestoreZapretCatalogCommand.Execution;
        Assert.True(model.Presets.Count > 60);Assert.DoesNotContain(model.Presets, p => p.Id == generated);
        Assert.False(Directory.Exists(Path.Combine(_directory, "zapret", "runtime")));
    }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true); }

    [Fact]
    public async Task PerSubscriptionRefreshCommandReusesCatalogIdentity()
    {
        var source = new RemoteSource();
        var profiles = new ProfileCatalog(new ProtectedProfileCatalogStore(_directory), new ProxyImporter(), source);
        var rules = new RuleBook(new ProtectedRoutingStore(_directory), new RuleDocumentCodec());
        using var model = new ShellViewModel(false);
        model.AttachLive(profiles, rules, new Connection(), new Probe(), action => action(), (_, _) => { });
        await model.ImportAsync("https://example.org/private-token", "");
        var original = Assert.Single(model.Subscriptions);var selected = profiles.State.SelectedId!;
        await profiles.ToggleFavoriteAsync(selected);
        for (var i = 0; i < 2; i++)
        {
            model.RefreshSubscriptionCommand.Execute(Assert.Single(model.Subscriptions));
            await model.RefreshSubscriptionCommand.Execution;
            Assert.Equal(original.Id, Assert.Single(model.Subscriptions).Id);Assert.Single(model.Profiles);
        }
        Assert.Equal(3, source.Calls);Assert.Equal(selected, profiles.State.SelectedId);Assert.Contains(selected, profiles.State.Favorites);
    }

    [Fact]
    public async Task TunElevationHandoffDoesNotStartUnprivilegedConnection()
    {
        var profiles = new ProfileCatalog(new ProtectedProfileCatalogStore(_directory), new ProxyImporter(), new Source());
        var rules = new RuleBook(new ProtectedRoutingStore(_directory), new RuleDocumentCodec());
        using var model = new ShellViewModel(false);
        model.AttachLive(profiles, rules, new Connection(), new Probe(), action => action(), (_, _) => { });
        await model.ImportAsync("socks5://127.0.0.1:9#Test", "Local");model.IsTun = true;
        var calls = 0;
        model.RequestElevation = action => { Assert.Equal("vpn", action);calls++;return Task.FromResult(true); };
        model.ConnectCommand.Execute(null);await model.ConnectCommand.Execution;
        Assert.Equal(1, calls);Assert.False(model.Connected);Assert.False(model.IsBusy);
        model.RequestElevation = _ => Task.FromResult(false);
        model.ConnectCommand.Execute(null);await model.ConnectCommand.Execution;
        Assert.True(model.Connected);
    }

    [Fact]
    public async Task TelegramOpenAndCopyStartActualListenerBeforeSharingItsLink()
    {
        using var reserved = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);reserved.Start();
        var port = ((System.Net.IPEndPoint)reserved.LocalEndpoint).Port;reserved.Stop();
        var preferences = new Sol.Core.Settings.UserPreferences { TelegramPort = port };
        using var telegram = new Sol.Infrastructure.Telegram.TelegramProxyService();telegram.Configure(port, null);
        var profiles = new ProfileCatalog(new ProtectedProfileCatalogStore(_directory), new ProxyImporter(), new Source());
        var rules = new RuleBook(new ProtectedRoutingStore(_directory), new RuleDocumentCodec());
        using var model = new ShellViewModel(false);
        string? opened = null, copied = null;
        model.AttachLive(profiles, rules, new Connection(), new Probe(), action => action(), (_, _) => { },
            () => preferences, value => preferences = value, telegram: telegram,
            openUri: link => { Assert.True(telegram.IsRunning);opened = link;return Task.CompletedTask; },
            copyText: link => { Assert.True(telegram.IsRunning);copied = link; });
        model.OpenTelegramCommand.Execute(null);await model.OpenTelegramCommand.Execution;
        Assert.True(model.TelegramProxyRunning);Assert.Equal(telegram.ProxyLink, opened);
        Assert.Equal(telegram.SecretHex, preferences.TelegramSecret);
        telegram.Stop();
        model.CopyTelegramCommand.Execute(null);await model.CopyTelegramCommand.Execution;
        Assert.Equal(opened, copied);Assert.Equal(telegram.Port, preferences.TelegramPort);
        model.Events.Add("[tg-proxy] test " + telegram.SecretHex);
        model.ConfigureDiagnostics(text => copied = text, () => preferences);
        model.CopyDiagnosticsCommand.Execute(null);await model.CopyDiagnosticsCommand.Execution;
        Assert.NotNull(copied);Assert.DoesNotContain(telegram.SecretHex, copied);Assert.Contains("[секрет скрыт]", copied);
        using var client = new System.Net.Sockets.TcpClient();
        await client.ConnectAsync(System.Net.IPAddress.Loopback, telegram.Port);
        Assert.True(client.Connected);
    }

    [Fact]
    public async Task ImportedPolicyIsProjectedEditableAndGroupSelectionPersistsWithoutStartingVpn()
    {
        var profiles = new ProfileCatalog(new ProtectedProfileCatalogStore(_directory), new ProxyImporter(), new Source());
        var rules = new RuleBook(new ProtectedRoutingStore(_directory), new RuleDocumentCodec(() => profiles.State.Groups));
        using var model = new ShellViewModel(false);
        model.AttachLive(profiles, rules, new Connection(), new Probe(), action => action(), (_, _) => { });
        await model.ImportAsync(PolicyImportTests.Configuration, "Policy");
        Assert.Equal(4, model.ProxyGroups.Count);Assert.Equal(4, model.Rules.Count);
        var group = model.ProxyGroups.First(g => g.Kind == ProxyGroupKind.Select);
        await model.ChooseProxyGroupAsync(group.Id);Assert.False(model.Connected);Assert.Contains(group.Name, model.SelectedName);
        var source = model.Subscriptions.Single();
        model.SaveSingleConditionRule(null, RuleValueKind.Domain, "user.example", "group:" + group.Id);
        Assert.Equal(group.Id, rules.State.Rules[0].TargetId);Assert.Equal(RouteAction.Group, rules.State.Rules[0].Action);
        var yaml = model.ExportRulesYaml();Assert.Contains(group.Name, yaml);
        model.SaveRulesYaml(yaml, yaml, model.RulesRevision);
        await model.UpdateSubscriptionAsync(source, PolicyImportTests.Configuration, source.Name);
        Assert.Equal(5, model.Rules.Count);Assert.Equal(4, model.ProxyGroups.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SubscriptionDeletionPrunesCopiedGroupsAndRepairsRulesWithOrWithoutAnActiveConnection(bool connected)
    {
        var catalog = new ProfileCatalog(new ProtectedProfileCatalogStore(_directory), new ProxyImporter(), new Source());
        var rules = new RuleBook(new ProtectedRoutingStore(_directory), new RuleDocumentCodec());
        var connection = new Connection();using var model = new ShellViewModel(false);
        model.AttachLive(catalog, rules, connection, new Probe(), action => action(), (_, _) => { });
        await model.ImportAsync(PolicyImportTests.Configuration, "Remove");var source = model.Subscriptions.Single();
        var oldGroup = catalog.State.Groups.First();var oldProfile = catalog.State.Profiles.First();var provider = catalog.State.RuleProviders.Single();
        await model.ImportAsync("socks5://127.0.0.1:10003#Keep", "Keep");
        var keep = catalog.State.Profiles.Single(p => p.SubscriptionId != source.Id);
        await model.SaveProxyGroupAsync(new("copy", "Copy", ProxyGroupKind.Select, [oldGroup.Id, oldProfile.Id], SelectedMemberId: oldGroup.Id));
        await model.SaveProxyGroupAsync(new("mixed", "Mixed", ProxyGroupKind.Fallback, [oldProfile.Id, keep.Id]));
        rules.SaveRule(new("custom-target", RouteKind.Domain, "private.example", RouteAction.Group, TargetId: oldGroup.Id));
        rules.SaveRule(new("custom-provider", RouteKind.Native, "RULE-SET," + provider.EngineName, RouteAction.Reject));
        await catalog.SelectGroupAsync("copy");model.SelectedSubscriptionId = source.Id;
        if (connected) { model.ConnectCommand.Execute(null);await model.ConnectCommand.Execution;Assert.True(model.Connected);model.AllowLiveConfiguration = false; }
        model.DeleteSubscriptionCommand.Execute(source);await model.DeleteSubscriptionCommand.Execution;
        Assert.Equal(connected ? 1 : 0, connection.Disconnects);Assert.False(model.Connected);
        Assert.DoesNotContain(catalog.State.Subscriptions, s => s.Id == source.Id);Assert.Single(catalog.State.Profiles);
        Assert.Equal(new[] { "REJECT" }, catalog.State.Groups.Single(g => g.Id == "copy").Members);
        Assert.Equal("REJECT", catalog.State.Groups.Single(g => g.Id == "copy").SelectedMemberId);
        Assert.Equal(new[] { keep.Id }, catalog.State.Groups.Single(g => g.Id == "mixed").Members);
        Assert.Empty(catalog.State.RuleProviders);Assert.DoesNotContain(rules.State.Rules, r => r.SubscriptionId == source.Id);
        Assert.Equal(RouteAction.Reject, rules.State.Rules.Single(r => r.Id == "custom-target").Action);
        Assert.False(rules.State.Rules.Single(r => r.Id == "custom-provider").Enabled);Assert.Equal(keep.SubscriptionId, model.SelectedSubscriptionId);
        new ProtectedProfileCatalogStore(_directory).Load().Value.Validate();
        Sol.Infrastructure.Mihomo.MihomoConfiguration.Compose(catalog.State.Profiles, keep.Id, new(19090, 19091, new string('s', 64)), rules.State.Rules, [], catalog.State.Groups, "copy", []);
    }

    [Fact]
    public async Task GroupBrowserUsesActualAutomaticSelectionAndClearsItAfterDisconnect()
    {
        var profiles = new ProfileCatalog(new ProtectedProfileCatalogStore(_directory), new ProxyImporter(), new Source());
        var rules = new RuleBook(new ProtectedRoutingStore(_directory), new RuleDocumentCodec());
        var connection = new Connection();using var model = new ShellViewModel(false);
        model.AttachLive(profiles, rules, connection, new Probe(), action => action(), (_, _) => { });
        await model.ImportAsync(PolicyImportTests.Configuration, "Policy");
        var automatic = model.ProxyGroups.First(g => g.Kind == ProxyGroupKind.UrlTest);
        Assert.Null(model.CurrentGroupMember(automatic.Id));
        Assert.Equal(automatic.Members.Order(), model.GroupProfileIds(automatic.Id).Order());
        connection.Runtime = [new(automatic.Id, automatic.Members.Last(), 127, true)];
        model.ConnectCommand.Execute(null);await model.ConnectCommand.Execution;
        await model.RefreshProxyRuntimeAsync(default);
        Assert.Equal(automatic.Members.Last(), model.CurrentGroupMember(automatic.Id));
        Assert.Contains(model.TargetName(automatic.Members.Last()), model.GroupCurrentLabel(automatic.Id));
        Assert.Equal("127 мс", model.GroupMemberPing(automatic.Id));
        Assert.Equal("socks5", model.ServerProtocol(model.Profiles[0].Id));
        await connection.DisconnectAsync();
        Assert.Null(model.CurrentGroupMember(automatic.Id));Assert.Equal("—", model.GroupMemberPing(automatic.Id));
        model.ConnectCommand.Execute(null);await model.ConnectCommand.Execution;
        var late = new TaskCompletionSource<IReadOnlyList<ProxyRuntime>>(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.RuntimeRead = () => late.Task;
        var pending = model.RefreshProxyRuntimeAsync(default);
        await connection.DisconnectAsync();model.ConnectCommand.Execute(null);await model.ConnectCommand.Execution;
        late.SetResult(connection.Runtime);await pending;
        Assert.Null(model.CurrentGroupMember(automatic.Id)); // A response from the previous session cannot select the new session's automatic node.
    }
}
