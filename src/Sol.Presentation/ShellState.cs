using Sol.Core.Settings;
using Sol.Presentation.Rules;
using System.Collections.ObjectModel;
using Sol.Presentation.Collections;
namespace Sol.Presentation;

public sealed partial class ShellViewModel : IRulesListModel
{
    public BulkObservableCollection<ServerProfile> Profiles { get; } = [];
    public BulkObservableCollection<SubscriptionInfo> Subscriptions { get; } = [];
    System.Collections.IEnumerable IRulesListModel.Rows => RulesView;
    public BulkObservableCollection<RuleRow> Rules { get; } = [];
    public BulkObservableCollection<CustomDomainSet> DomainSets { get; } = [];
    public BulkObservableCollection<string> Events { get; } = [];
    public BulkObservableCollection<ZapretPreset> Presets { get; } = [];
    public BulkObservableCollection<StrategyScore> Scores { get; } = [];
    public BulkObservableCollection<ProbeRow> ZapretProbeRows { get; } = [];
    public ListCollectionView ServersView { get; private set; } = null!;
    public ListCollectionView RulesView { get; private set; } = null!;
    public ListCollectionView ZapretPresetsView { get; private set; } = null!;
    public ListCollectionView AutoScoresView { get; private set; } = null!;
    public IReadOnlyDictionary<string,StrategyScore> ZapretScores => Scores.ToDictionary(score=>score.Id);
    private readonly HashSet<string> _favorites = ["server-1","server-4"];
    private readonly HashSet<string> _strategyFavorites = ["alt11"];
    private readonly Dictionary<string,SiteRule> _rules = [];
    private readonly Dictionary<string,string> _pings = [];
    public IReadOnlySet<string> ZapretFavoriteIds => _strategyFavorites;
    public event Action? AutoReviewRequested;
    public Func<bool> ConfirmProxyConflict { get; set; } = () => true;
    private bool _showProxyConflict;
    public bool ShowProxyConflict { get => _connection?.HasProxyConflict ?? _showProxyConflict; set => _showProxyConflict = value; }
    private string _page="home",_search="",_ruleSearch="",_zapretSearch="";
    private string? _selectedSubscriptionId;
    public string Page { get=>_page;set=>Set(ref _page,value); }
    public string Search { get=>_search;set{Set(ref _search,value);RefreshViews();} }
    public string RuleSearch { get=>_ruleSearch;set{Set(ref _ruleSearch,value);RefreshViews();} }
    public string ZapretSearch { get=>_zapretSearch;set{Set(ref _zapretSearch,value);RefreshViews();} }
    public string? SelectedSubscriptionId { get=>_selectedSubscriptionId;set{if (_selectedSubscriptionId == value) return;Set(ref _selectedSubscriptionId,value);SyncRules();RefreshViews();} }
    private ServerProfile? _selected;
    public ServerProfile? Selected { get=>_selected;set{Set(ref _selected,value);Changed(nameof(SelectedName));} }
    private ZapretPreset? _preset;
    public ZapretPreset SelectedZapretPreset { get=>_preset??Presets.FirstOrDefault()??new ZapretPreset("none", "Стратегия не выбрана", "");set{Set(ref _preset,value);Changed(nameof(ZapretDescription));} }
    public string SelectedName => _connection?.Snapshot.ActiveName ?? (SelectedGroupId is { } group ? "Группа: " + TargetName(group) : Selected?.Name) ?? "Сервер не выбран";
    public string StrategyText { get; set; } = "# Демонстрационные параметры стратегии\n--filter-tcp=443\n--filter-l7=tls\n--example-strategy=ALT11";
    private bool _connected,_zapret,_telegram,_transition,_tun,_global,_favoritesOnly,_zapretFavoritesOnly;
    public bool Connected { get=>_connected;set{Set(ref _connected,value);Changed(nameof(VpnStateTitle));} }
    public bool ZapretEnabled { get=>_zapret;set=>Set(ref _zapret,value); }
    public bool TelegramProxyRunning { get=>_telegram;set=>Set(ref _telegram,value); }
    public bool VpnTransition { get=>_transition;set=>Set(ref _transition,value); }
    public bool VpnHasError { get; set; }
    public bool IsBusy=>VpnTransition || _working > 0 || _zapretService?.Snapshot.Transition == true;
    public bool IsTun { get=>_tun;set=>Set(ref _tun,value); }
    public bool IsProxy=>!IsTun;
    public bool IsGlobal { get=>_global;set=>Set(ref _global,value); }
    public bool CanConfigure=>IsReady && !IsBusy && !IsAutoRunning && (!Connected || AllowLiveConfiguration);public bool CanEditRules=>CanConfigure;public bool CanEditZapret=>(_demo || _zapretService is not null) && !IsBusy && !IsAutoRunning;
    public bool FavoritesOnly { get=>_favoritesOnly;set{Set(ref _favoritesOnly,value);RefreshViews();} }
    public bool ZapretFavoritesOnly { get=>_zapretFavoritesOnly;set{Set(ref _zapretFavoritesOnly,value);RefreshViews();} }
    public string VpnStateTitle=>VpnTransition?"Подключение…":Connected?"VPN подключён":VpnHasError?"Не удалось подключиться":"VPN отключён";
    public string VpnActionTitle=>Connected?"Отключиться":"Подключиться";
    public string ServerCount=>$"Серверов: {Profiles.Count}";
    public string ServerPingDescription=>_demo ? "Демонстрационные результаты проверки пинга" : "TCP, ICMP или HTTP через mihomo";
    public string ZapretVisibleCount=>$"Стратегий: {Presets.Count}";
    public string ZapretRunLabel=>ZapretEnabled?"Обход включён":"Обход выключен";
    public string ZapretActiveName=>SelectedZapretPreset.DisplayName;
    public string ZapretDescription=>(ZapretEnabled?"Включён · ":"Пресет · ")+ZapretActiveName;
    public string TelegramProxyStatus=>TelegramProxyRunning?(_demo ? "Включён · Демонстрация" : "Включён · MTProto → WebSocket"):"Выключен";
    public string TelegramProxyEndpoint=>"127.0.0.1:"+(_telegramService?.Port.ToString() ?? TelegramPortInput);
    public bool IsServerFavorite(string id)=>_favorites.Contains(id);
    public string ServerPing(string id)=>_pings.GetValueOrDefault(id,"—");
    public void Notice(string text){Message=text;AppendEvent($"{DateTime.Now:HH:mm:ss}  {text}");}
    private void RefreshViews(){ServersView?.Refresh();RulesView?.Refresh();ZapretPresetsView?.Refresh();AutoScoresView?.Refresh();}
    public void ApplyDisplayState(string state)
    {
        Connected=false;VpnTransition=false;VpnHasError=false;ZapretEnabled=false;TelegramProxyRunning=false;
        Message="Визуальный проект · демонстрационные данные";
        switch(state.ToLowerInvariant())
        {
            case "connected":Connected=true;ZapretEnabled=true;TelegramProxyRunning=true;break;
            case "loading":VpnTransition=true;break;
            case "error":VpnHasError=true;Message="Не удалось подключиться. Проверьте соединение и повторите попытку.";break;
            case "empty":Profiles.Clear();Subscriptions.Clear();Selected=null;break;
        }
        Changed(nameof(VpnStateTitle));
    }
    private void Seed()
    {
        Subscriptions.Add(new("main","Основная подписка","https://example.org/demo",DateTimeOffset.Now,6,"до 03.12.2026"));
        Subscriptions.Add(new("reserve","Резервная подписка","https://example.net/demo",DateTimeOffset.Now.AddHours(-3),3,"Без ограничения"));
        string[] names=["🇳🇱 Нидерланды · Amsterdam","🇩🇪 Германия · Frankfurt","🇫🇮 Финляндия · Helsinki","🇫🇷 Франция · Paris","🇸🇪 Швеция · Stockholm","🇨🇭 Швейцария · Zurich","🇬🇧 Великобритания · London","🇵🇱 Польша · Warsaw","🇺🇸 США · New York"];
        for(var index=0;index<names.Length;index++)Profiles.Add(new("server-"+index,index<6?"main":"reserve",names[index]));
        _selected=Profiles[1];_selectedSubscriptionId=_selected.SubscriptionId;SeedPresets();
        foreach(var (kind,value,action) in new[]{(RuleValueKind.Geosite,"youtube","vpn-zapret"),(RuleValueKind.FullDomain,"check.torproject.org","vpn-zapret"),(RuleValueKind.Domain,"telegram.org","vpn"),(RuleValueKind.Domain,"example.org","direct"),(RuleValueKind.Process,"Discord.exe","vpn"),(RuleValueKind.Domain,"ads.example","block")})SaveSingleConditionRule(null,kind,value,action);
        Rules[^1].Enabled=false;
        DomainSets.Add(new("Рабочие сервисы",["example.org","cdn.example.org"]));DomainSets.Add(new("Медиа",["video.example","static.example"]));
        foreach(var domain in new[]{"youtube.com","discord.com","googlevideo.com","telegram.org"})ZapretProbeRows.Add(new(domain));
        foreach(var preset in Presets.Take(4))Scores.Add(new(preset.Id,preset.DisplayName,"TLS 1.2 ✓ · TLS 1.3 ✓ · HTTPS ✓"));
        Events.Add("12:04:31  Интерфейс готов · демонстрационные данные");Events.Add("12:04:32  mihomo: пример сообщения компонента");Events.Add("12:04:33  zapret: пример статуса стратегии");Events.Add("12:04:34  Telegram: пример результата проверки");
    }
    private void SeedPresets(){foreach(var preset in new[]{new ZapretPreset("alt11","Flowseal (ALT11)","Flowseal/zapret-discord-youtube"),new("alt8","Flowseal (ALT8)","Flowseal/zapret-discord-youtube"),new("asterlike","Asterlike · Universal","Asterlike/zapret2UI"),new("noob","TheFirstNoob · Standard","TheFirstNoob/Zapret-2-GUI"),new("split","Split · Базовая","Встроенная стратегия")})Presets.Add(preset);}
    private async Task SimulateConnection(){VpnTransition=true;await Task.Delay(650);Connected=!Connected;VpnTransition=false;Status=VpnStateTitle;Health="Демонстрационное состояние · сеть не изменяется";}
    private async Task SimulateAuto(){IsAutoRunning=true;AutoStatus="Проверяем демонстрационные варианты…";AutoReviewRequested?.Invoke();await Task.Delay(900);IsAutoRunning=false;AutoStatus="Демонстрационный подбор завершён";AutoBestLabel="Лучший вариант: Flowseal (ALT11)";}
    private async Task SimulateSource(string source){CatalogSourceProgress=source;await Task.Delay(700);CatalogSourceProgress=null;Notice("Демонстрационный каталог обновлён");}
    public async Task CheckServerPingsAsync(IReadOnlyCollection<string>? ids = null){if(!_demo){await CheckLivePingsAsync(ids);return;}IsPingingServers=true;var targets=Profiles.Where(p=>ids is null || ids.Contains(p.Id)).ToArray();for(var i=0;i<targets.Length;i++){await Task.Delay(80);_pings[targets[i].Id]=(24+i*11)+" мс";Changed(nameof(ServerPing));}IsPingingServers=false;}
    public Task InitializeAsync(){_startBackground?.Invoke();return Task.CompletedTask;}
    public async Task ShutdownAsync()
    {
        try { if (_connection is not null) await _connection.DisconnectAsync(); }
        finally { try { if (_zapretService is not null) await _zapretService.StopAsync(); } finally { _telegramService?.Stop(); } }
    }
    public void Dispose() { _lifetime.Cancel();foreach (var cleanup in _liveCleanup) cleanup();_liveCleanup.Clear(); }
    public void SaveServerPingSettings(ServerPingMode mode,string url,int timeout){if(!Uri.TryCreate(url,UriKind.Absolute,out _))throw new InvalidOperationException("Введите URL.");PingMode=mode;PingUrl=url;PingTimeoutMs=timeout;}
    public Task ImportAsync(string url,string name){if(!_demo)return ImportLiveAsync(url,name,null);var id=Guid.NewGuid().ToString("N");Subscriptions.Add(new(id,string.IsNullOrWhiteSpace(name)?"Новая подписка":name,url,DateTimeOffset.Now,1,"Срок не указан"));Profiles.Add(new(id+"-1",id,"Новый демонстрационный сервер"));Message="Импортировано: 1 сервер (демонстрация)";return Task.CompletedTask;}
    public Task UpdateSubscriptionAsync(SubscriptionInfo old,string url,string name){if(!_demo)return ImportLiveAsync(url,name,old.Id);var index=Subscriptions.IndexOf(old);Subscriptions[index]=old with{Url=url,Name=string.IsNullOrWhiteSpace(name)?old.Name:name};Message="Подписка обновлена (демонстрация)";return Task.CompletedTask;}
    public void SaveStrategyArguments(string text){if(!_demo){SaveLiveStrategy(text);return;}StrategyText=text;Notice("Демонстрационные параметры сохранены");}
    public void SaveDomainSet(string name,string[] domains){if(!_demo){(_ruleBook??throw new InvalidOperationException("Данные не загружены.")).SaveSet(name,domains);return;}var existing=DomainSets.FirstOrDefault(set=>set.Name==name);if(existing!=null)DomainSets.Remove(existing);DomainSets.Add(new(name,domains));Changed(nameof(DomainSets));}
    public void DeleteDomainSet(string name){if(!_demo){(_ruleBook??throw new InvalidOperationException("Данные не загружены.")).DeleteSet(name);return;}var existing=DomainSets.FirstOrDefault(set=>set.Name==name);if(existing!=null)DomainSets.Remove(existing);}
    public SiteRule? GetEditableRule(string id)=>_ruleBook is not null ? EditableCoreRule(id) : _rules.GetValueOrDefault(id);
    public void ResetEditableRule(string id) { if (_catalog?.State.ImportedRules.FirstOrDefault(r => r.Id == id) is { } source) _ruleBook!.ResetImportedRule(source); }
    public void SaveSingleConditionRule(string? id,RuleValueKind kind,string value,string direction,int conditionIndex=0,bool useZapret=false)
    {
        if (!_demo)
        {
            var book = _ruleBook ?? throw new InvalidOperationException("Данные не загружены.");
            var previous = book.State.Rules.FirstOrDefault(rule => rule.Id == id);
            var source = previous?.SubscriptionId ?? SelectedSubscriptionId ?? throw new InvalidOperationException("Сначала добавьте или выберите подписку.");
            if (direction.StartsWith("group:", StringComparison.Ordinal) && !GroupRuleActions(sourceId: source).Any(c => c.Value == direction))
                throw new InvalidOperationException("Выберите сервер или группу из этой подписки.");
            book.SaveRule(new(id ?? Guid.NewGuid().ToString("N"), CoreKind(kind), value.Trim(), CoreAction(direction), previous?.Enabled ?? true,
                TargetId: direction.StartsWith("group:", StringComparison.Ordinal) ? direction[6..] : null,
                SubscriptionId: source, Modified: true, NoResolve: previous?.NoResolve ?? false, UseZapret: useZapret));
            return;
        }
        if(string.IsNullOrWhiteSpace(value))throw new InvalidOperationException("Введите значение.");
        id??=Guid.NewGuid().ToString("N");var encoded=kind switch{RuleValueKind.Process=>"process:",RuleValueKind.Ip=>"ip:",RuleValueKind.FullDomain=>"full:",RuleValueKind.Geosite=>"geosite:",RuleValueKind.CustomGeosite=>"sol-set:",RuleValueKind.Keyword=>"keyword:",RuleValueKind.Geoip=>"geoip:",_=>"domain:"};
        var data=new SiteRule(id,value,[encoded+value],direction,true,UseZapret:useZapret);_rules[id]=data;
        var existing=Rules.FirstOrDefault(rule=>rule.Id==id);var index=existing==null?Rules.Count:Rules.IndexOf(existing);if(existing!=null)Rules.Remove(existing);
        RuleRow row=null!;row=new(){Id=id,Name=value,
            Badge=kind switch { RuleValueKind.Domain=>"DOMAIN", RuleValueKind.FullDomain=>"FULL", RuleValueKind.Geosite=>"GEOSITE", RuleValueKind.CustomGeosite=>"НАБОР", RuleValueKind.Keyword=>"KEYWORD", RuleValueKind.Geoip=>"GEOIP", RuleValueKind.Ip=>"IP", RuleValueKind.Process=>"PROCESS", _=>"ПРАВИЛО" },
            UseZapret=useZapret||direction=="vpn-zapret",Direction=(direction switch { "vpn"=>"PROXY", "direct"=>"DIRECT", "block"=>"BLOCK", "zapret"=>"ZAPRET", "vpn-zapret"=>"PROXY", _=>direction })+(useZapret||direction=="vpn-zapret"?" / ZAPRET":""),MatchSummary=kind+", "+value,Toggle=new Command(_=>{row.Enabled=!row.Enabled;_rules[id]=_rules[id] with{Enabled=row.Enabled};Changed(nameof(Rules));}),Delete=new Command(_=>{Rules.Remove(row);_rules.Remove(id);}),MoveUp=new Command(_=>MoveRuleRelative(id,Rules[Math.Max(0,Rules.IndexOf(row)-1)].Id,false)),MoveDown=new Command(_=>MoveRuleRelative(id,Rules[Math.Min(Rules.Count-1,Rules.IndexOf(row)+1)].Id,true))};Rules.Insert(index,row);
    }
    public void MoveRuleRelative(string id,string target,bool after){if(!_demo){SafeRuleChange(()=>_ruleBook!.Move(id,target,after));return;}var row=Rules.FirstOrDefault(rule=>rule.Id==id);var other=Rules.FirstOrDefault(rule=>rule.Id==target);if(row==null||other==null||row==other)return;Rules.Remove(row);Rules.Insert(Math.Min(Rules.Count,Rules.IndexOf(other)+(after?1:0)),row);}
    private static string KindName(RuleValueKind kind)=>kind switch{RuleValueKind.Geosite=>"GEOSITE",RuleValueKind.FullDomain=>"DOMAIN",RuleValueKind.Process=>"PROCESS-NAME",RuleValueKind.Ip=>"IP-CIDR",RuleValueKind.Geoip=>"GEOIP",RuleValueKind.Keyword=>"DOMAIN-KEYWORD",RuleValueKind.CustomGeosite=>"CUSTOM-GEOSITE",_=>"DOMAIN-SUFFIX"};
    public string ExportRulesYaml()=>_ruleBook?.Export(SelectedSubscriptionId ?? "") ?? "# Демонстрационные правила · изменения только в памяти\nrules:\n"+string.Join("\n",Rules.Select(row=>{var data=_rules[row.Id];var decoded=RuleValues.Decode(data.Domains[0]);var action=data.Direction switch{"vpn"=>"PROXY","vpn-zapret"=>"AUTO","direct"=>"DIRECT","zapret"=>"ZAPRET",_=>"REJECT"};return "  "+(row.Enabled?"- ":"# - ")+KindName(decoded.Kind)+","+decoded.Value+","+action+(data.UseZapret?"+ZAPRET":"");}))+"\n";
    public int ValidateRulesYaml(string text)=>_ruleBook?.ValidateDocument(text, SelectedSubscriptionId ?? "") ?? ParseYaml(text).Count;
    public int SaveRulesYaml(string text,string baseline,Guid? revision=null,string? expectedSource=null)
    {
        if(expectedSource is not null && expectedSource != SelectedSubscriptionId) throw new InvalidOperationException("Выбрана другая подписка. Перечитайте правила перед сохранением.");
        if(baseline!=ExportRulesYaml())throw new InvalidOperationException("Список изменился. Перечитайте правила.");
        if (_ruleBook is not null) return _ruleBook.SaveDocument(text, revision ?? _ruleBook.Revision, SelectedSubscriptionId ?? throw new InvalidOperationException("Выберите подписку."));
        var parsed=ParseYaml(text);Rules.Clear();_rules.Clear();
        foreach(var item in parsed){SaveSingleConditionRule(null,item.Kind,item.Value,item.Action,useZapret:item.UseZapret);Rules[^1].Enabled=item.Enabled;}
        return parsed.Count;
    }
    private static List<(RuleValueKind Kind,string Value,string Action,bool Enabled,bool UseZapret)> ParseYaml(string text)
    {
        var result=new List<(RuleValueKind,string,string,bool,bool)>();var line=0;
        foreach(var raw in text.Split('\n'))
        {
            line++;var value=raw.Trim();var enabled=true;
            if(value.StartsWith('#')){var comment=value[1..].TrimStart();if(!comment.StartsWith('-'))continue;value=comment;enabled=false;}
            if(value.Length==0||value is "rules:" or "rules: []")continue;
            if(!value.StartsWith('-'))throw new RuleYamlException(line,"Ожидается строка - TYPE,значение,действие");
            var parts=value[1..].Trim().Split(',');if(parts.Length!=3||string.IsNullOrWhiteSpace(parts[1]))throw new RuleYamlException(line,"Ожидается TYPE,значение,действие");
            var kind=parts[0].Trim().ToUpperInvariant() switch{"DOMAIN"=>RuleValueKind.FullDomain,"DOMAIN-SUFFIX"=>RuleValueKind.Domain,"GEOSITE"=>RuleValueKind.Geosite,"GEOIP"=>RuleValueKind.Geoip,"PROCESS-NAME" or "PROCESS-PATH"=>RuleValueKind.Process,"DOMAIN-KEYWORD"=>RuleValueKind.Keyword,"CUSTOM-GEOSITE"=>RuleValueKind.CustomGeosite,"IP-CIDR" or "IP-CIDR6"=>RuleValueKind.Ip,_=>throw new RuleYamlException(line,"Неизвестный тип условия")};
            var target=parts[2].Trim().ToUpperInvariant();var useZapret=target.EndsWith("+ZAPRET",StringComparison.Ordinal);if(useZapret)target=target[..^7];
            var action=target switch{"PROXY"=>"vpn","AUTO"=>"vpn-zapret","DIRECT"=>"direct","ZAPRET"=>"zapret","REJECT" or "BLOCK"=>"block",_=>throw new RuleYamlException(line,"Неизвестное действие")};
            if(useZapret && action is not ("vpn" or "vpn-zapret"))throw new RuleYamlException(line,"zapret добавляется к прокси");
            result.Add((kind,parts[1].Trim(),action,enabled,useZapret));
        }
        return result;
    }
}
