namespace Sol.Core.Engines;

public enum EnginePhase { Stopped, Starting, Running, Stopping, Faulted }
public sealed record EngineSnapshot(EnginePhase Phase, int? ProcessId = null, string? Version = null, string? Error = null);

public interface IMihomoEngine : IAsyncDisposable
{
    EngineSnapshot Snapshot { get; }
    event Action<EngineSnapshot>? Changed;
    IReadOnlyList<string> RecentLogs { get; }
    Task StartAsync(string configuration, int controllerPort, string secret, CancellationToken cancellationToken);
    Task ValidateAsync(string configuration, string secret, CancellationToken cancellationToken);
    Task RecordConfigurationAsync(string configuration, string secret, CancellationToken cancellationToken);
    Task StopAsync(CancellationToken cancellationToken = default);
}
