namespace Sol.Core.Routing;

public sealed record GeoDomainEntry(int Type, string Value);
public interface IGeoDataCatalog
{
    Task<IReadOnlyList<string>?> GetCachedTagsAsync(bool ip, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>?>(null);
    Task<IReadOnlyList<string>> GetTagsAsync(bool ip, bool update, CancellationToken cancellationToken);
    Task<IReadOnlyList<GeoDomainEntry>> GetDomainsAsync(string tag, CancellationToken cancellationToken);
}
