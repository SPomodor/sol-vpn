using Sol.Core.Profiles;
using Sol.Core.Settings;

namespace Sol.Core.Diagnostics;

public sealed record ProfileLatency(string Id, int? Milliseconds, string? Error = null);
public interface ILatencyProbe
{
    Task ProbeAsync(IReadOnlyList<ProxyProfile> profiles, ServerPingMode mode, string url, int timeoutMs,
        IProgress<ProfileLatency> progress, CancellationToken cancellationToken);
    Task<bool> CheckHttpsAsync(CancellationToken cancellationToken);
}
