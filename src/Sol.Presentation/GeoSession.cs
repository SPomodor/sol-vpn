using Sol.Core.Routing;

namespace Sol.Presentation;

public sealed partial class ShellViewModel
{
    public bool CanDiscoverDomains => _demo || _domains is not null;
    public Task<string[]> DiscoverDomainsAsync(string root, CancellationToken token) =>
        (_domains ?? throw new InvalidOperationException("Поиск доменов недоступен.")).FindAsync(root, token);
    public Task<IReadOnlyList<string>> GeoTagsAsync(bool ip, bool update, CancellationToken token) =>
        (_geo ?? throw new InvalidOperationException("Каталог геоданных недоступен.")).GetTagsAsync(ip, update, token);
    public Task<IReadOnlyList<string>?> CachedGeoTagsAsync(bool ip, CancellationToken token) =>
        (_geo ?? throw new InvalidOperationException("Каталог геоданных недоступен.")).GetCachedTagsAsync(ip, token);
    public Task<IReadOnlyList<GeoDomainEntry>> GeoDomainsAsync(string tag, CancellationToken token) =>
        (_geo ?? throw new InvalidOperationException("Каталог геоданных недоступен.")).GetDomainsAsync(tag, token);
}
