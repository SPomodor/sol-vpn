namespace Sol.Core.Diagnostics;

public enum EngineReadinessStatus { Available, Unavailable, Unauthorized, TimedOut, Incompatible, InvalidResponse }

// API availability is deliberately separate from VPN session state.
public sealed record EngineReadiness(EngineReadinessStatus Status, string? Version = null);

public interface IMihomoDiagnostics
{
    Task<EngineReadiness> CheckAsync(int port, string secret, CancellationToken cancellationToken);
}
