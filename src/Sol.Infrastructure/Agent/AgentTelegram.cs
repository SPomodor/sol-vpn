using Sol.Core.Diagnostics;

namespace Sol.Infrastructure.Agent;

public sealed class AgentTelegram : ITelegramProxy
{
    private readonly AgentSession _session;
    private readonly Action<AgentStatus> _changed;
    private (bool Running, int Port, string Secret, string? Error) _last;
    public AgentTelegram(AgentSession session)
    {
        _session = session;_last = (IsRunning, Port, SecretHex, StartError);
        _changed = _ => { var next = (IsRunning, Port, SecretHex, StartError);if (_last == next) return;_last = next;StateChanged?.Invoke(); };session.Changed += _changed;
    }
    public bool IsRunning => _session.State.TelegramRunning;
    public int Port => _session.State.TelegramPort;
    public string SecretHex => _session.State.TelegramSecret;
    public string ProxyLink => $"tg://proxy?server=127.0.0.1&port={Port}&secret=dd{SecretHex}";
    public string? StartError => _session.State.TelegramError;
    public event Action? StateChanged;
    public event Action<string>? LogLine { add { } remove { } } // AgentSession forwards the shared event stream once.
    public void Configure(int port, string? secret) => _session.Command(AgentOperation.TelegramConfigure, new AgentTelegramSettings(port, secret));
    public bool Start() { _session.Command(AgentOperation.TelegramStart);return IsRunning; }
    public void Stop() => _session.Command(AgentOperation.TelegramStop);
    public Task<string> CheckAsync(bool media, CancellationToken token) => _session.Client.CallAsync<string>(AgentOperation.TelegramCheck, media, token);
    public void Dispose() => _session.Changed -= _changed;
}
