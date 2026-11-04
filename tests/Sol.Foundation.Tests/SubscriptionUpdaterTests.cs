using Sol.Core.Profiles;
using Sol.Core.Settings;
using Sol.Infrastructure.Profiles;

namespace Sol.Foundation.Tests;

public sealed class SubscriptionUpdaterTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SOL.Updater.Tests", Guid.NewGuid().ToString("N"));
    private sealed class Source : ISubscriptionSource
    {
        public int Calls;
        public bool Offline;
        public Task<SubscriptionContent> FetchAsync(Uri url, CancellationToken token)
        {
            Calls++;
            if (Offline) throw new InvalidOperationException("offline");
            return Task.FromResult(new SubscriptionContent("socks5://127.0.0.1:9#Server " + Calls, null));
        }
    }
    [Fact]
    public async Task SuccessfulScheduledRefreshKeepsFavoriteAndSelection()
    {
        var source = new Source();var catalog = new ProfileCatalog(new ProtectedProfileCatalogStore(_directory), new ProxyImporter(), source);
        await catalog.ImportAsync("https://example.org/sub/private-token", "Test", null, default);
        var selected = catalog.State.SelectedId!;await catalog.ToggleFavoriteAsync(selected, default);
        var notices = new List<string>();
        var updater = new SubscriptionUpdater(catalog, () => new() { SubscriptionRefreshMinutes = 15 }, notices.Add);
        await updater.RefreshDueAsync(DateTimeOffset.UtcNow.AddMinutes(16), default);
        Assert.Equal(2, source.Calls);Assert.Equal(selected, catalog.State.SelectedId);Assert.Contains(selected, catalog.State.Favorites);
        Assert.Single(notices);Assert.DoesNotContain("private-token", notices[0]);
    }
    [Fact]
    public async Task FailedRefreshPreservesSnapshotAndUsesIncreasingBackoff()
    {
        var source = new Source();var catalog = new ProfileCatalog(new ProtectedProfileCatalogStore(_directory), new ProxyImporter(), source);
        await catalog.ImportAsync("https://example.org/sub/private-token", "Test", null, default);
        var original = catalog.State;source.Offline = true;
        var updater = new SubscriptionUpdater(catalog, () => new() { SubscriptionRefreshMinutes = 15 }, _ => { });
        var now = DateTimeOffset.UtcNow.AddMinutes(16);
        await updater.RefreshDueAsync(now, default);Assert.Equal(2, source.Calls);Assert.Same(original, catalog.State);
        await updater.RefreshDueAsync(now.AddMinutes(4), default);Assert.Equal(2, source.Calls);
        await updater.RefreshDueAsync(now.AddMinutes(5), default);Assert.Equal(3, source.Calls);
        await updater.RefreshDueAsync(now.AddMinutes(14), default);Assert.Equal(3, source.Calls);Assert.Same(original, catalog.State);
    }
    [Fact]
    public async Task DisabledScheduleAndLocalImportsDoNotMakeNetworkRequests()
    {
        var source = new Source();var catalog = new ProfileCatalog(new ProtectedProfileCatalogStore(_directory), new ProxyImporter(), source);
        await catalog.ImportAsync("https://example.org/sub", "Remote", null, default);
        await catalog.ImportAsync("socks5://127.0.0.1:9#local", "Local", null, default);
        var updater = new SubscriptionUpdater(catalog, () => new() { AutoRefreshSubscriptions = false }, _ => { });
        await updater.RefreshDueAsync(DateTimeOffset.UtcNow.AddDays(30), default);Assert.Equal(1, source.Calls);
    }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
}
