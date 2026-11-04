using System.Text.Json;

namespace Sol.Core.Profiles;

public sealed record ProxyProfile(string Id, string SubscriptionId, string Name, JsonElement Parameters)
{
    public string EngineName => "SOL-" + Id;
    public override string ToString() => $"ProxyProfile {{ Id = {Id}, Parameters = [redacted] }}";
}
public sealed record ImportedProxy(string Name, JsonElement Parameters)
{
    public override string ToString() => "ImportedProxy { Parameters = [redacted] }";
}
public sealed record Subscription(string Id, string Name, string Url, DateTimeOffset UpdatedAt, DateTimeOffset? ExpiresAt, bool AutomaticName = false)
{
    public override string ToString() => $"Subscription {{ Id = {Id}, Url = [redacted] }}";
}
public sealed record ProfileCatalogState
{
    public ProxyProfile[] Profiles { get; init; } = [];
    public Subscription[] Subscriptions { get; init; } = [];
    public string[] Favorites { get; init; } = [];
    public string? SelectedId { get; init; }
    public void Validate()
    {
        if (Profiles is null || Subscriptions is null || Favorites is null || Profiles.Length > 10000 || Subscriptions.Length > 1000)
            throw new InvalidDataException("Недопустимый каталог профилей.");
        if (Profiles.Any(p => p is null || string.IsNullOrWhiteSpace(p.Id) || string.IsNullOrWhiteSpace(p.Name) || p.Name.Length > 256 || p.Parameters.ValueKind != JsonValueKind.Object) ||
            Subscriptions.Any(s => s is null || string.IsNullOrWhiteSpace(s.Id) || s.Url is null || string.IsNullOrWhiteSpace(s.Name)))
            throw new InvalidDataException("Повреждён каталог профилей.");
        var ids = Profiles.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        var subscriptions = Subscriptions.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        if (ids.Count != Profiles.Length || subscriptions.Count != Subscriptions.Length ||
            Profiles.Any(p => !subscriptions.Contains(p.SubscriptionId)) || Favorites.Any(id => !ids.Contains(id)) ||
            (SelectedId is not null && !ids.Contains(SelectedId))) throw new InvalidDataException("Нарушены связи каталога профилей.");
    }
    public override string ToString() => $"ProfileCatalogState {{ Profiles = {Profiles.Length}, Subscriptions = {Subscriptions.Length} }}";
}
public sealed record ProfileCatalogSnapshot(Guid Revision, ProfileCatalogState Value);
public interface IProfileCatalogStore
{
    ProfileCatalogSnapshot Load();
    ProfileCatalogSnapshot Save(ProfileCatalogState value, Guid expectedRevision);
}
public interface IProxyImporter { IReadOnlyList<ImportedProxy> Parse(string content); }
public sealed record SubscriptionContent(string Text, DateTimeOffset? ExpiresAt, string? Title = null)
{
    public override string ToString() => "SubscriptionContent { Text = [redacted] }";
}
public interface ISubscriptionSource { Task<SubscriptionContent> FetchAsync(Uri url, CancellationToken cancellationToken); }
