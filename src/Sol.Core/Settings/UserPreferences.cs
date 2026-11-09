namespace Sol.Core.Settings;

public enum ServerPingMode { Tcp, Icmp, Mihomo }

public sealed record UserPreferences
{
    public ServerPingMode PingMode { get; init; } = ServerPingMode.Tcp;
    public string PingUrl { get; init; } = "https://cp.cloudflare.com/generate_204";
    public int PingTimeoutMs { get; init; } = 5000;
    public int ControllerPort { get; init; } = 17891;
    public int MixedPort { get; init; } = 17890;
    public bool UseTun { get; init; }
    public bool GlobalRouting { get; init; }
    public string Theme { get; init; } = "Default";
    public bool StartInterfaceInTray { get; init; } = true;
    public bool RestoreVpnAfterRestart { get; init; } = true;
    public bool VpnWasConnected { get; init; }
    public bool RestoreZapretAfterRestart { get; init; } = true;
    public bool ZapretWasRunning { get; init; }
    public bool RestoreTelegramAfterRestart { get; init; } = true;
    public bool TelegramWasRunning { get; init; }
    public bool SuspendTelegramRules { get; init; }
    public bool AllowLiveConfiguration { get; init; } = true;
    public bool WarnProxyConflict { get; init; } = true;
    public bool AutoPreferVpn { get; init; } = true;
    public bool AutoRefreshSubscriptions { get; init; } = true;
    public int SubscriptionRefreshMinutes { get; init; } = 720;
    // Accept the retired field in protected v1 documents without restoring merging.
    [System.Text.Json.Serialization.JsonPropertyName("MergeSubscriptions")]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool LegacyMergeSubscriptions { get => false; init { } }
    public string SelectedSubscriptionId { get; init; } = "";
    public int TelegramPort { get; init; } = 1443;
    public string TelegramSecret { get; init; } = "";
    public string ZapretPresetId { get; init; } = "community.combo.recommended";
    public string ZapretFavorites { get; init; } = "";
    public bool ZapretQuic { get; init; } = true;
    public bool ZapretVoice { get; init; }
    public bool ZapretGlobal { get; init; }
    public bool AutoUpdateFlowsealCatalog { get; init; }
    public bool AutoUpdateAsterlikeCatalog { get; init; }
    public bool AutoUpdateNoobCatalog { get; init; }
    public bool FastStrategyCheck { get; init; } = true;
    public int StrategyScope { get; init; }
    public string ControllerSecret { get; init; } = "";

    public void Validate()
    {
        if (!Enum.IsDefined(PingMode)) throw new ArgumentException("Неизвестный режим проверки.");
        if (Theme is not ("Default" or "Light" or "Dark")) throw new ArgumentException("Неизвестная тема.");
        if (SubscriptionRefreshMinutes is < 15 or > 43200) throw new ArgumentException("Недопустимый интервал обновления подписок.");
        if (SelectedSubscriptionId is null || SelectedSubscriptionId.Length > 160 || SelectedSubscriptionId.Any(char.IsControl)) throw new ArgumentException("Недопустимый выбранный источник.");
        if (ZapretPresetId is null || ZapretPresetId.Length > 160 || ZapretFavorites is null || ZapretFavorites.Length > 160000 ||
            ZapretFavorites.Split('\n').Any(id => id.Length > 160) || StrategyScope is < 0 or > 2) throw new ArgumentException("Недопустимые настройки zapret2.");
        if (TelegramPort is < 1 or > 65535 || TelegramSecret is null || (TelegramSecret.Length > 0 &&
            (TelegramSecret.Length != 32 || !TelegramSecret.All(Uri.IsHexDigit)))) throw new ArgumentException("Недопустимые настройки Telegram-прокси.");
        if (!Uri.TryCreate(PingUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo) || PingUrl.Length > 2048)
            throw new ArgumentException("Укажите HTTP(S) URL без логина и пароля.");
        if (PingTimeoutMs is < 500 or > 60000) throw new ArgumentException("Таймаут должен быть от 500 до 60000 мс.");
        if (ControllerPort is < 1 or > 65535) throw new ArgumentException("Порт должен быть от 1 до 65535.");
        if (MixedPort is < 1 or > 65535 || MixedPort == ControllerPort) throw new ArgumentException("Локальный порт прокси должен отличаться от порта контроллера.");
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
