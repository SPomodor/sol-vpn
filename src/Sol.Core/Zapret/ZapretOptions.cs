namespace Sol.Core.Zapret;

public sealed record ZapretOptions(string PresetId = "balanced", bool Quic = true, bool DiscordVoice = false, bool Global = false, string? RuleHostList = null, string? MixedHostList = null, bool AutoPreferVpn = true);
public sealed record ZapretPreset(string Id, string Name, string Description, string Source = "SOL / bol-van", bool RequiresTcpTimestamps = false)
{
    public string Provider => Source.Contains("Flowseal/zapret-discord-youtube") ? "Flowseal" : Source.Contains("Asterlike") ? "Asterlike" : Source.Contains("TheFirstNoob") ? "TheFirstNoob" : "SOL";
    public string CatalogLabel => (Id.StartsWith("generated.") ? "Сгенерирован" : Id.StartsWith("online.") ? "Сохранённый" : "Встроенный") + " · " + Provider;
    public string DisplayName => Name switch { "Combo recommended" => "Комбо · рекомендованный", "Combo VK" => "Комбо · VK", "Combo ALT10" => "Комбо · ALT10", "Combo ALT11" => "Комбо · ALT11", "Combo multisplit" => "Комбо · multisplit", "Combo ALT" => "Комбо · ALT", "Combo window" => "Комбо · окно", _ => Name };
}

