using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Sol.Core.Profiles;

public sealed class ProfileCatalog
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
        var imported = _importer.Parse(content.Text);
        if (imported.Count == 0) throw new InvalidOperationException("Подписка не содержит поддерживаемых серверов.");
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
            await CommitAsync(state with { Profiles = merged,
                Subscriptions = state.Subscriptions.Where(s => s.Id != id).Append(subscription).ToArray(),
                Favorites = state.Favorites.Where(ids.Contains).ToArray(),
                SelectedId = state.SelectedId is { } selected && ids.Contains(selected) ? selected : merged.FirstOrDefault()?.Id }, cancellationToken).ConfigureAwait(false);
            return profiles.Length;
        }
        finally { _operations.Release(); }
    }

    public Task SelectAsync(string id, CancellationToken token = default) => UpdateAsync(state =>
        state.Profiles.Any(p => p.Id == id) ? state with { SelectedId = id } : throw new InvalidOperationException("Сервер больше не существует."), token);
    public Task ToggleFavoriteAsync(string id, CancellationToken token = default) => UpdateAsync(state =>
    {
        if (!state.Profiles.Any(p => p.Id == id)) throw new InvalidOperationException("Сервер больше не существует.");
        return state with { Favorites = state.Favorites.Contains(id) ? state.Favorites.Where(value => value != id).ToArray() : [.. state.Favorites, id] };
    }, token);
    public Task DeleteAsync(string id, CancellationToken token = default) => UpdateAsync(state =>
    {
        var remaining = state.Profiles.Where(p => p.SubscriptionId != id).ToArray();
        var ids = remaining.Select(p => p.Id).ToHashSet();
        return state with { Profiles = remaining, Subscriptions = state.Subscriptions.Where(s => s.Id != id).ToArray(),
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
