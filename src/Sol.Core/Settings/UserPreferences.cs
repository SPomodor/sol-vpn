namespace Sol.Core.Settings;

public enum ServerPingMode { Tcp, Icmp, Mihomo }

public sealed record UserPreferences
{
    public ServerPingMode PingMode { get; init; } = ServerPingMode.Tcp;
    public string PingUrl { get; init; } = "https://cp.cloudflare.com/generate_204";
    public int PingTimeoutMs { get; init; } = 5000;
    public int ControllerPort { get; init; } = 9090;
    public string ControllerSecret { get; init; } = "";

    public void Validate()
    {
        if (!Enum.IsDefined(PingMode)) throw new ArgumentException("Неизвестный режим проверки.");
        if (!Uri.TryCreate(PingUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo) || PingUrl.Length > 2048)
            throw new ArgumentException("Укажите HTTP(S) URL без логина и пароля.");
        if (PingTimeoutMs is < 500 or > 60000) throw new ArgumentException("Таймаут должен быть от 500 до 60000 мс.");
        if (ControllerPort is < 1 or > 65535) throw new ArgumentException("Порт должен быть от 1 до 65535.");
        if (ControllerSecret is null || ControllerSecret.Length > 4096 || ControllerSecret.Any(char.IsControl))
            throw new ArgumentException("Недопустимый ключ API.");
    }

    // Records otherwise include credentials in their generated diagnostic text.
    public override string ToString() => $"UserPreferences {{ PingMode = {PingMode}, ControllerPort = {ControllerPort}, Secret = [redacted] }}";
}

public sealed record PreferencesSnapshot(Guid Revision, UserPreferences Value);

public interface IPreferencesStore
{
    PreferencesSnapshot Load();
    PreferencesSnapshot Save(UserPreferences value, Guid expectedRevision);
}

public sealed class PreferencesConflictException() : IOException("Настройки изменены другим экземпляром SOL. Перезапустите приложение перед сохранением.");
