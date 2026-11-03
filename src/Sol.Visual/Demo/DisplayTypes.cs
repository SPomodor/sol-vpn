using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace Sol.Visual.Demo;

// Display data only. These types have no relation to the SOL core assemblies.
public class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null) { field = value;Changed(name); }
}
public sealed class Command(Action<object?> action, Func<bool>? enabled = null) : ICommand
{
    public bool CanExecute(object? parameter) => enabled?.Invoke() ?? true;
    public void Execute(object? parameter) { if (CanExecute(parameter)) action(parameter); }
    public event EventHandler? CanExecuteChanged;
    public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
public sealed record ServerProfile(string Id, string SubscriptionId, string Name);
public sealed class DemoServerComparer(IReadOnlySet<string> favorites) : System.Collections.IComparer
{
    public int Compare(object? first, object? second)
    {
        if(first is not ServerProfile a || second is not ServerProfile b)return 0;
        var priority=favorites.Contains(b.Id).CompareTo(favorites.Contains(a.Id));
        return priority!=0?priority:StringComparer.CurrentCultureIgnoreCase.Compare(a.Name,b.Name);
    }
}
public sealed record SubscriptionInfo(string Id, string Name, string Url, DateTimeOffset UpdatedAt, int Count, string ExpiryDescription);
public enum RuleOrigin { User, Subscription, BuiltIn }
public enum RuleValueKind { Domain, FullDomain, Geosite, Keyword, Ip, Geoip, Process, CustomGeosite }
public sealed record SiteRule(string Id, string Name, string[] Domains, string Direction, bool Enabled, RuleOrigin Origin = RuleOrigin.User, string[]? Ips = null, string[]? Processes = null);
public sealed record CustomDomainSet(string Name, string[] Domains);
public sealed record ZapretPreset(string Id, string DisplayName, string Source) { public string Name => DisplayName;public string Description => "Демонстрационные параметры выбранной стратегии"; }
public sealed record StrategyScore(string Id, string Name, string Summary);
public sealed record DemoStrategySource(string[] Arguments);
public sealed class ProbeRow(string domain) : Observable { public string Domain => domain;public string Tls12 => "✓";public string Tls13 => "✓";public string Https => "200 OK"; }
public sealed class RuleRow : Observable
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string MatchSummary { get; init; } = "Демонстрационное условие";
    public string Source => "Локальное правило";
    public string Direction { get; init; } = "PROXY";
    private bool _enabled = true;
    public bool Enabled { get => _enabled;set => Set(ref _enabled, value); }
    public bool CanEdit => true;public bool CanDelete => true;public bool CanReorder => true;
    public required Command Toggle { get; init; }public required Command Delete { get; init; }
    public required Command MoveUp { get; init; }public required Command MoveDown { get; init; }
}
public static class RuleValues
{
    public static (RuleValueKind Kind, string Value) Decode(string text, bool ip = false)
    {
        foreach (var (prefix, kind) in new[] { ("process:",RuleValueKind.Process),("ip:",RuleValueKind.Ip),("full:",RuleValueKind.FullDomain),("domain:",RuleValueKind.Domain),("geosite:",RuleValueKind.Geosite),("geoip:",RuleValueKind.Geoip),("keyword:",RuleValueKind.Keyword),("sol-set:",RuleValueKind.CustomGeosite) })
            if (text.StartsWith(prefix)) return (kind, text[prefix.Length..]);
        return (ip ? RuleValueKind.Ip : RuleValueKind.Domain, text);
    }
}
public static class CustomDomainSets { public static CustomDomainSet Create(string name, string[] domains) => new(name.Trim(), domains); }
public static class ZapretRuleTargets { public static bool IsDpiAction(string action) => action == "zapret"; }
public static class DemoCatalog
{
    public static string[] Tags => ["youtube", "telegram", "discord", "google", "private", "ru", "netflix", "openai"];
    public static (int Type, string Value)[] Domains(string tag) => [(2,tag + ".com"),(3,"cdn." + tag + ".com"),(2,"api." + tag + ".com")];
}
public enum ServerPingMode { Tcp, Icmp, Xray }
public static class ServerPingOptions
{
    public static string[] PresetUrls => ["https://www.gstatic.com/generate_204", "https://cp.cloudflare.com/generate_204", "https://captive.apple.com/hotspot-detect.html"];
}
public static class RuleYaml { public const int MaxLength = 512000; }
public sealed class RuleYamlException(int line, string message) : InvalidOperationException(message) { public int Line => line; }
public sealed class DiagnosticSnapshot : ObservableCollection<string>
{
    public void Refresh(IEnumerable<string> source, string query, string component)
    {
        Clear();foreach (var line in source.Where(line => line.Contains(query, StringComparison.OrdinalIgnoreCase) && (component == "Все" || line.Contains(component, StringComparison.OrdinalIgnoreCase))).Take(256)) Add(line);
    }
}
public sealed record RuleKindChoice(RuleValueKind Kind, string Label, string Hint, string Example) { public override string ToString() => Label; }
public sealed record RuleActionChoice(string Value, string Label) { public override string ToString() => Label; }
public sealed class RuleConditionDraft
{
    public static RuleKindChoice[] Choices => [new(RuleValueKind.Domain,"DOMAIN","Сайт и его поддомены.","example.org"),new(RuleValueKind.FullDomain,"DOMAIN FULL","Точное имя сайта.","check.torproject.org"),new(RuleValueKind.Geosite,"GEOSITE","Набор доменов.","youtube"),new(RuleValueKind.CustomGeosite,"СВОЙ GEOSITE","Собственный набор.","my-sites"),new(RuleValueKind.Keyword,"KEYWORD","Слово в домене.","example"),new(RuleValueKind.Ip,"IP / CIDR","IP-адрес или подсеть.","1.1.1.1/32"),new(RuleValueKind.Geoip,"GEOIP","Группа адресов.","ru"),new(RuleValueKind.Process,"PROCESS","Имя приложения.","Discord.exe")];
    public RuleKindChoice SelectedKind { get; set; } = Choices[0];public string Value { get; set; } = "";
    public string[] CustomSuggestions { get; set; } = [];
    public string[] Suggestions => SelectedKind.Kind == RuleValueKind.CustomGeosite ? CustomSuggestions : SelectedKind.Kind == RuleValueKind.Process ? ["Discord.exe","Telegram.exe","browser.exe"] : DemoCatalog.Tags;
    public string Hint => SelectedKind.Hint;public string Example => SelectedKind.Example;
    public RuleConditionDraft(string? value = null) { if(value != null) { var decoded=RuleValues.Decode(value);SelectedKind=Choices.First(choice=>choice.Kind==decoded.Kind);Value=decoded.Value; } }
}
public sealed class RuleEditorModel
{
    public RuleActionChoice[] ActionChoices { get; } = [new("vpn","PROXY"),new("vpn-zapret","AUTO"),new("direct","Напрямую · DIRECT"),new("zapret","Обход DPI · ZAPRET"),new("block","Блокировать · BLOCK")];
    public ObservableCollection<RuleConditionDraft> Conditions { get; } = [];
    public RuleActionChoice Action { get; }public string Title { get; }public bool CanReset => false;public string ResetLabel => "Сбросить";public bool HasLegacyConditions => false;
    public RuleEditorModel(SiteRule? existing) { Title=existing==null?"Новое правило":"Редактирование правила";Action=ActionChoices.FirstOrDefault(action=>action.Value==existing?.Direction)??ActionChoices[1];Conditions.Add(new(existing?.Domains.FirstOrDefault())); }
}
