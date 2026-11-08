using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Sol.Core.Profiles;

public sealed partial class ProfileCatalog
{
    private readonly IProfileCatalogStore _store;
    private readonly IProxyImporter _importer;
    private readonly ISubscriptionSource _source;
    private readonly SemaphoreSlim _operations = new(1);
    private ProfileCatalogSnapshot _snapshot;
    public ProfileCatalogState State => _snapshot.Value;
    public event Action? Changed;
    public ProfileCatalog(IProfileCatalogStore store, IProxyImporter importer, ISubscriptionSource source)
    { _store = store; _importer = importer; _source = source; _snapshot = store.Load(); }

    public async Task<int> ImportAsync(string input, string name, string? subscriptionId, CancellationToken cancellationToken)
    {
        // Fetch outside the write gate: a slow server must not block local selection.
        var remote = Uri.TryCreate(input.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == "https";
        var expected = subscriptionId is null ? null : State.Subscriptions.FirstOrDefault(s => s.Id == subscriptionId);
        var content = remote ? await _source.FetchAsync(uri!, cancellationToken).ConfigureAwait(false) : new SubscriptionContent(input, null);
        var document = _importer.ParseConfiguration(content.Text);
        var providerProxies = new Dictionary<string, ImportedProxy[]>();
        var importedCount = document.Proxies.Count;
        foreach (var provider in document.ProxyProviders ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            var loaded = await _source.FetchAsync(provider.Url, cancellationToken).ConfigureAwait(false);
            var nodes = _importer.Parse(loaded.Text).ToArray();
            if ((importedCount += nodes.Length) > 10000) throw new InvalidOperationException("Суммарный размер источников превышает 10000 серверов.");
            if (!providerProxies.TryAdd(provider.Name, nodes)) throw new InvalidOperationException("Повторяющийся источник серверов.");
        }
        IReadOnlyList<ImportedProxy> imported = document.Proxies.Concat(providerProxies.Values.SelectMany(value => value)).ToArray();
        if (imported.Count == 0 || imported.Count > 10000) throw new InvalidOperationException("Подписка должна содержать от 1 до 10000 поддерживаемых серверов.");
        await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = State;
            if (subscriptionId is not null && !state.Subscriptions.Any(s => s.Id == subscriptionId))
                throw new InvalidOperationException("Подписка была удалена во время обновления.");
            if (subscriptionId is not null && state.Subscriptions.First(s => s.Id == subscriptionId) != expected)
                throw new InvalidOperationException("Подписка уже изменена другой операцией. Повторите обновление.");
            var id = subscriptionId ?? (remote ? state.Subscriptions.FirstOrDefault(s => s.Url == uri!.AbsoluteUri)?.Id : null)
                ?? Guid.NewGuid().ToString("N");
            var existingIds = state.Profiles.Where(p => p.SubscriptionId == id).GroupBy(p => Fingerprint(p.Parameters))
                .ToDictionary(group => group.Key, group => group.OrderBy(p => p.Id == state.SelectedId ? 0 : 1).First().Id);
            var profiles = imported.Select(p => new ProxyProfile(existingIds.GetValueOrDefault(Fingerprint(p.Parameters)) ?? id + "-" + Fingerprint(p.Parameters), id, p.Name, p.Parameters.Clone()))
                .DistinctBy(p => p.Id).ToArray();
            var merged = state.Profiles.Where(p => p.SubscriptionId != id).Concat(profiles).ToArray();
            var ids = merged.Select(p => p.Id).ToHashSet();
            var old = state.Subscriptions.FirstOrDefault(s => s.Id == id);
            var automatic = string.IsNullOrWhiteSpace(name) || old is not null && name == old.Name &&
                (old.AutomaticName || remote && old.Name == uri!.IdnHost);
            var title = automatic ? content.Title ?? old?.Name ?? (remote ? uri!.IdnHost : "Локальный импорт") : name.Trim();
            var subscription = new Subscription(id, title[..Math.Min(title.Length, 128)], remote ? uri!.AbsoluteUri : "", DateTimeOffset.UtcNow, content.ExpiresAt, automatic);
            var policy = ResolvePolicy(id, document, imported, profiles, providerProxies, state.Groups, state.Profiles);
            var groups = state.Groups.Where(g => g.SubscriptionId != id).Concat(policy.Groups).ToArray();
            var available = merged.Select(p => p.Id).Concat(groups.Select(g => g.Id)).Concat(["DIRECT", "REJECT"]).ToHashSet();
            string? Repair(string? member)
            {
                if (member is null || available.Contains(member)) return member;
                var oldProfile = state.Profiles.FirstOrDefault(p => p.Id == member && p.SubscriptionId == id);
                var replacement = oldProfile is null ? [] : profiles.Where(p => p.Name == oldProfile.Name).ToArray();
                return replacement.Length == 1 ? replacement[0].Id : null;
            }
            groups = groups.Select(g =>
            {
                if (g.SubscriptionId is not null) return g;
                var members = g.Members.Select(Repair).OfType<string>().Distinct().ToArray();
                if (members.Length == 0) members = ["REJECT"];
                var selected = Repair(g.SelectedMemberId);
                return g with { Members = members, SelectedMemberId = selected is not null && members.Contains(selected) ? selected : members[0] };
            }).ToArray();
            await CommitAsync(state with { Profiles = merged,
                Groups = groups, ImportedRules = state.ImportedRules.Where(r => r.SubscriptionId != id).Concat(policy.Rules).ToArray(),
                RuleProviders = state.RuleProviders.Where(p => p.SubscriptionId != id).Concat(policy.RuleProviders).ToArray(),
                SelectedGroupId = groups.Any(g => g.Id == state.SelectedGroupId) ? state.SelectedGroupId : null,
                Subscriptions = state.Subscriptions.Where(s => s.Id != id).Append(subscription).ToArray(),
                Favorites = state.Favorites.Select(Repair).OfType<string>().Where(ids.Contains).Distinct().ToArray(),
                SelectedId = Repair(state.SelectedId) is { } selected && ids.Contains(selected) ? selected : merged.FirstOrDefault()?.Id }, cancellationToken).ConfigureAwait(false);
            return profiles.Length;
        }
        finally { _operations.Release(); }
    }

    public Task SelectAsync(string id, CancellationToken token = default) => UpdateAsync(state =>
    {
        var profile = state.Profiles.FirstOrDefault(p => p.Id == id) ?? throw new InvalidOperationException("Сервер больше не существует.");
        var primary = state.Groups.FirstOrDefault(g => g.SubscriptionId == profile.SubscriptionId && g.Name.Equals("PROXY", StringComparison.OrdinalIgnoreCase));
        return state with { SelectedId = id, SelectedGroupId = null,
            Groups = state.Groups.Select(g => g.Id == primary?.Id && g.Kind == ProxyGroupKind.Select && g.Members.Contains(id) ? g with { SelectedMemberId = id } : g).ToArray() };
    }, token);
    public Task ToggleFavoriteAsync(string id, CancellationToken token = default) => UpdateAsync(state =>
    {
        if (!state.Profiles.Any(p => p.Id == id)) throw new InvalidOperationException("Сервер больше не существует.");
        return state with { Favorites = state.Favorites.Contains(id) ? state.Favorites.Where(value => value != id).ToArray() : [.. state.Favorites, id] };
    }, token);
    public Task DeleteAsync(string id, CancellationToken token = default) => UpdateAsync(state =>
    {
        var remaining = state.Profiles.Where(p => p.SubscriptionId != id).ToArray();
        var ids = remaining.Select(p => p.Id).ToHashSet();
        var removed = state.Groups.Where(g => g.SubscriptionId == id).Select(g => g.Id).Concat(state.Profiles.Where(p => p.SubscriptionId == id).Select(p => p.Id)).ToHashSet();
        var groups = state.Groups.Where(g => g.SubscriptionId != id).Select(g =>
        {
            var members = g.Members.Where(m => !removed.Contains(m)).ToArray();
            if (members.Length == 0) members = ["REJECT"];
            return g with { Members = members, SelectedMemberId = members.Contains(g.SelectedMemberId ?? "") ? g.SelectedMemberId : members[0] };
        }).ToArray();
        return state with { Profiles = remaining, Subscriptions = state.Subscriptions.Where(s => s.Id != id).ToArray(),
            Groups = groups, ImportedRules = state.ImportedRules.Where(r => r.SubscriptionId != id).ToArray(),
            RuleProviders = state.RuleProviders.Where(p => p.SubscriptionId != id).ToArray(), SelectedGroupId = removed.Contains(state.SelectedGroupId ?? "") ? null : state.SelectedGroupId,
            Favorites = state.Favorites.Where(ids.Contains).ToArray(), SelectedId = state.SelectedId is { } selected && ids.Contains(selected) ? selected : remaining.FirstOrDefault()?.Id };
    }, token);

    private async Task UpdateAsync(Func<ProfileCatalogState, ProfileCatalogState> change, CancellationToken token)
    {
        await _operations.WaitAsync(token).ConfigureAwait(false);
        try { await CommitAsync(change(State), token).ConfigureAwait(false); }
        finally { _operations.Release(); }
    }
    private async Task CommitAsync(ProfileCatalogState value, CancellationToken token)
    {
        value.Validate();
        var revision = _snapshot.Revision;
        _snapshot = await Task.Run(() => _store.Save(value, revision), token).ConfigureAwait(false);
        Changed?.Invoke();
    }
    private static string Fingerprint(JsonElement data)
    {
        // Sorted keys keep identities stable across YAML/JSON formatting and renames.
        string Canonical(JsonElement element, string? key = null) => key == "short-id" &&
            (element.ValueKind == JsonValueKind.Null || element.ValueKind == JsonValueKind.String && element.GetString() == "null")
            ? "\"\"" : element.ValueKind switch
        {
            JsonValueKind.Object => "{" + string.Join(",", element.EnumerateObject().Where(p => p.Name != "name").OrderBy(p => p.Name, StringComparer.Ordinal)
                .Select(p => JsonSerializer.Serialize(p.Name) + ":" + Canonical(p.Value, p.Name))) + "}",
            JsonValueKind.Array => "[" + string.Join(",", element.EnumerateArray().Select(value => Canonical(value))) + "]",
            _ => element.GetRawText()
        };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical(data))));
    }
}
