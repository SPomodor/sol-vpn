namespace Sol.Core.Diagnostics;

public interface ITelegramProxy : IDisposable
{
    bool IsRunning { get; }
    int Port { get; }
    string SecretHex { get; }
    string ProxyLink { get; }
    string? StartError { get; }
    event Action? StateChanged;
    event Action<string>? LogLine;
    void Configure(int port, string? secret);
    bool Start();
    void Stop();
    Task<string> CheckAsync(bool media, CancellationToken cancellationToken);
}
