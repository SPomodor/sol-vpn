using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Sol.Infrastructure.Geo;
using Sol.Infrastructure.Telegram;
using Sol.Infrastructure.Zapret;
using Sol.Infrastructure.Profiles;
using Sol.Infrastructure.Mihomo;

if (!args.Any(a => a is "--all" or "--telegram" or "--telegram-all-dcs" or "--geo" or "--catalogs" or "--validate-profiles" or "--inspect-routing" or "--subscription-policy" or "--subscription-stdin"))
{
    Console.WriteLine("SOL outbound/loopback check: --all | --telegram | --telegram-all-dcs | --geo | --catalogs | --validate-profiles | --inspect-routing | --subscription-policy [--output=path]. Profile validation reads the protected catalog and starts mihomo on isolated loopback ports. No system capture or driver is started.");
    return 0;
}
var directory = Path.GetFullPath(args.FirstOrDefault(a => a.StartsWith("--output="))?[9..]
    ?? Path.Combine("artifacts", "online-qa", Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(directory);
var results = new System.Collections.Concurrent.ConcurrentBag<CheckResult>();
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
var token = deadline.Token;
var suppliedSubscriptionUrl = args.Contains("--subscription-stdin") || args.Contains("--compare-saved-url") ? (await Console.In.ReadToEndAsync(token)).Trim() : null;
async Task Check(string name, Func<Task<(bool Passed, object Detail)>> action)
{
    var watch = Stopwatch.StartNew();
    try
    {
        var result = await action();results.Add(new(name, result.Passed, result.Detail, watch.ElapsedMilliseconds));
        Console.WriteLine($"{(result.Passed ? "PASS" : "FAIL")}: {name} · {JsonSerializer.Serialize(result.Detail)}");
    }
    catch (Exception error)
    {
        results.Add(new(name, false, new { Error = error.GetType().Name, error.Message }, watch.ElapsedMilliseconds));
        Console.WriteLine($"FAIL: {name} · {error.GetType().Name} · {error.Message}");
    }
}
bool Selected(string name) => args.Contains("--all") || args.Contains("--" + name);
var tasks = new List<Task>();
if (args.Contains("--subscription-policy") || args.Contains("--subscription-stdin")) tasks.Add(Check("subscription-policy", async () =>
{
    var state = new ProtectedProfileCatalogStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SOL", "state")).Load().Value;
    using var source = new HttpsSubscriptionSource();using var diagnostics = new MihomoDiagnostics();
    var totalProfiles = 0;var totalGroups = 0;var totalRules = 0;var index = 0;
    var metadata = new List<object>();
    var urls = args.Contains("--subscription-stdin") ? new[] { suppliedSubscriptionUrl! } : state.Subscriptions.Where(s => s.Url.Length > 0).Select(s => s.Url).Distinct().ToArray();
    foreach (var subscriptionUrl in urls)
    {
        var target = Path.Combine(directory, "subscription-" + index++);
        var response = await source.FetchAsync(new Uri(subscriptionUrl), token);
        if (args.Contains("--compare-useragents"))
            foreach (var agent in new[] { "mihomo/1.19.15", "ClashMetaForAndroid/2.11.17", "clash-verge/v2.4.0" })
            {
                using var variantSource = new HttpsSubscriptionSource(new SubscriptionAgentHandler(agent));
                var variant = new ProxyImporter().ParseConfiguration((await variantSource.FetchAsync(new Uri(subscriptionUrl), token)).Text);
                metadata.Add(new { Agent = agent, Profiles = variant.Proxies.Count, HasRuFast = variant.Proxies.Any(p => p.Name.Contains("RU FAST", StringComparison.OrdinalIgnoreCase)),
                    WireGuard = variant.Proxies.Count(p => p.Parameters.GetProperty("type").GetString() == "wireguard") });
            }
        var yaml = new YamlDotNet.RepresentationModel.YamlStream();yaml.Load(new StringReader(response.Text));
        var root = yaml.Documents[0].RootNode as YamlDotNet.RepresentationModel.YamlMappingNode;
        var warp = root?.Children.FirstOrDefault(p => p.Key.ToString() == "warp-common").Value as YamlDotNet.RepresentationModel.YamlMappingNode;
        var catalog = new Sol.Core.Profiles.ProfileCatalog(new ProtectedProfileCatalogStore(target), new ProxyImporter(), source);
        await catalog.ImportAsync(response.Text, "Subscription QA", null, token);
        if (args.Contains("--save-fixture"))
            await File.WriteAllBytesAsync(Path.Combine(target, "source-qa.dat"), System.Security.Cryptography.ProtectedData.Protect(
                System.Text.Encoding.UTF8.GetBytes(response.Text), System.Text.Encoding.UTF8.GetBytes("SOL.subscription.qa"), System.Security.Cryptography.DataProtectionScope.CurrentUser), token);
        var imported = catalog.State;
        var runtime = Path.Combine(target, "runtime");
        using var geo = new GeoDataCatalog(Path.Combine(target, "geo"));
        await geo.PrepareAsync(runtime, new(imported.Profiles, imported.SelectedId!, Sol.Core.Connections.CaptureMode.LocalOnly, false, true, false,
            imported.ImportedRules, [], imported.Groups, null, imported.RuleProviders), token);
        var secret = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var configuration = MihomoConfiguration.Compose(imported.Profiles, imported.SelectedId!, new(17891, 17890, secret), imported.ImportedRules, [], imported.Groups, null, imported.RuleProviders);
        await using var engine = new MihomoEngine(Path.GetFullPath("artifacts/engines/mihomo/mihomo.exe"), runtime, diagnostics);
        try { await engine.ValidateAsync(configuration, secret, token); }
        catch { await File.WriteAllLinesAsync(Path.Combine(target, "validation.log"), engine.RecentLogs, token);throw; }
        totalProfiles += imported.Profiles.Length;totalGroups += imported.Groups.Length;totalRules += imported.ImportedRules.Length;
        metadata.Add(new { Protocols = imported.Profiles.GroupBy(p => p.Parameters.GetProperty("type").GetString()).Select(g => new { Type = g.Key, Count = g.Count() }).ToArray(),
            Groups = imported.Groups.Select(g => new { g.Name, g.Kind, Members = g.Members.Length }).ToArray(),
            HasRuFast = imported.Profiles.Any(p => p.Name.Contains("RU FAST", StringComparison.OrdinalIgnoreCase)),
            RootFields = root?.Children.Keys.Select(k => k.ToString()).ToArray(), WarpFields = warp?.Children.Keys.Select(k => k.ToString()).ToArray(),
            WarpType = warp?.Children.FirstOrDefault(p => p.Key.ToString() == "type").Value?.ToString(),
            WarpName = warp?.Children.FirstOrDefault(p => p.Key.ToString() == "name").Value?.ToString() });
    }
    return (true, new { Subscriptions = index, Profiles = totalProfiles, Groups = totalGroups, Rules = totalRules, Metadata = metadata });
}));
if (args.Contains("--inspect-routing")) tasks.Add(Check("routing-metadata", () =>
{
    var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SOL", "state");
    var settings = new Sol.Infrastructure.Settings.ProtectedPreferencesStore(data).Load().Value;
    var routes = new ProtectedRoutingStore(data).Load().Value;
    var saved = new ProtectedProfileCatalogStore(data).Load().Value;
    var expectedUrl = args.Contains("--compare-saved-url") ? suppliedSubscriptionUrl : null;
    var ruFast = saved.Profiles.Where(p => p.Name.Contains("RU FAST", StringComparison.OrdinalIgnoreCase)).Select(p => p.Id).ToHashSet();
    return Task.FromResult<(bool, object)>((true, new { settings.AutoPreferVpn, settings.GlobalRouting,
        SavedCatalog = new { Profiles = saved.Profiles.Length, HasRuFast = ruFast.Count > 0,
            Protocols = saved.Profiles.GroupBy(p => p.Parameters.GetProperty("type").GetString()).Select(g => new { Type = g.Key, Count = g.Count() }).ToArray(),
            Subscriptions = saved.Subscriptions.Select(s => new { s.UpdatedAt, Profiles = saved.Profiles.Count(p => p.SubscriptionId == s.Id), MatchesExpectedUrl = expectedUrl is null ? (bool?)null : s.Url == expectedUrl,
                Host = Uri.TryCreate(s.Url, UriKind.Absolute, out var location) ? location.Host : null,
                SamePathAsExpected = expectedUrl is not null && Uri.TryCreate(expectedUrl, UriKind.Absolute, out var expected) && Uri.TryCreate(s.Url, UriKind.Absolute, out var current) && current.AbsolutePath == expected.AbsolutePath,
                ContainsExpectedSubscriptionId = expectedUrl is not null && Uri.TryCreate(expectedUrl, UriKind.Absolute, out var expectedId) && Uri.TryCreate(s.Url, UriKind.Absolute, out var savedId) && savedId.AbsolutePath.Contains(expectedId.Segments.Last().Trim('/'), StringComparison.Ordinal),
                QueryNames = Uri.TryCreate(s.Url, UriKind.Absolute, out var savedLocation) ? savedLocation.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(part => part.Split('=')[0]).ToArray() : [],
                FormatSuffix = new[] { "clash", "mihomo", "xray", "sing-box", "singbox", "v2ray" }.FirstOrDefault(format => Uri.TryCreate(s.Url, UriKind.Absolute, out var uri) && uri.AbsolutePath.TrimEnd('/').EndsWith("/" + format, StringComparison.OrdinalIgnoreCase)) }).ToArray(),
            Groups = saved.Groups.Select(g => new { g.Name, g.Kind, Members = g.Members.Length, IncludesRuFast = g.Members.Any(ruFast.Contains) }).ToArray() },
        Rules = routes.Rules.GroupBy(rule => new { rule.Kind, rule.Action, rule.Enabled }).Select(group => new { group.Key, Count = group.Count() }).ToArray() }));
}));
if (args.Contains("--validate-profiles")) tasks.Add(Check("validate-profiles", async () =>
{
    var state = new ProtectedProfileCatalogStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SOL", "state")).Load().Value;
    using var diagnostics = new MihomoDiagnostics();
    await using var engine = new MihomoEngine(Path.GetFullPath("artifacts/engines/mihomo/mihomo.exe"), Path.Combine(directory, "validation"), diagnostics);
    int FreePort() { using var listener = new TcpListener(IPAddress.Loopback, 0);listener.Start();return ((IPEndPoint)listener.LocalEndpoint).Port; }
    var controller = FreePort();var mixed = FreePort();while (mixed == controller) mixed = FreePort();
    var secret = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
    var config = MihomoConfiguration.Compose(state.Profiles, state.SelectedId ?? state.Profiles.First().Id, new(controller, mixed, secret));
    try
    {
        await engine.ValidateAsync(config, secret, token);
        await engine.StartAsync(config, controller, secret, token);
        using var control = new MihomoControl();
        await control.VerifyListenersAsync(controller, secret, mixed, false, token);
        await engine.StopAsync(token);
    }
    catch
    {
        // Engine logs are credential-redacted; keep them local rather than printing user data.
        await File.WriteAllLinesAsync(Path.Combine(directory, "validation.log"), engine.RecentLogs, token);
        throw;
    }
    return (true, new { Profiles = state.Profiles.Length });
}));
if (Selected("geo")) tasks.Add(Check("geo", async () =>
{
    using var geo = new GeoDataCatalog(Path.Combine(directory, "geo"));
    var sites = await geo.GetTagsAsync(false, false, token);
    var addresses = await geo.GetTagsAsync(true, false, token);
    var youtube = await geo.GetDomainsAsync("youtube", token);
    return (sites.Count > 100 && addresses.Count > 100 && youtube.Count > 0,
        new { GeositeTags = sites.Count, GeoipTags = addresses.Count, YouTubeEntries = youtube.Count });
}));
if (Selected("catalogs"))
{
    foreach (var source in new[] { "flowseal", "asterlike", "noob" }) tasks.Add(Check("catalog-" + source, async () =>
    {
        using var geo = new GeoDataCatalog(Path.Combine(directory, "catalog-geo-" + source));
        await using var catalog = new ZapretService("not-used", Path.Combine(directory, "catalog-" + source), geo, () => false);
        var result = await catalog.UpdateCatalogAsync(source, token);
        return (result.Accepted > 0, new { Source = source, result.Accepted, result.Added, result.Skipped, result.Commit, Total = catalog.Presets.Count });
    }));
}
if (Selected("telegram") || args.Contains("--telegram-all-dcs")) tasks.Add(Check("telegram", async () =>
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();
    using var telegram = new TelegramProxyService();telegram.Configure(port, null);
    var logs = new List<string>();telegram.LogLine += text => { lock (logs) if (logs.Count < 100) logs.Add(text); };
    if (!telegram.Start()) throw new InvalidOperationException("Could not start isolated loopback listener.");
    var chat = await telegram.CheckAsync(false, token);
    var media = await telegram.CheckAsync(true, token);
    var additional = args.Contains("--telegram-all-dcs")
        ? await Task.WhenAll(new[] { 1, 3, 4, 5, -1, -3, -4, -5 }.Select(async dc => new { Dc = dc, Result = await telegram.BridgeSelfTestAsync(dc, token) }))
        : [];
    telegram.Stop();
    string[] captured;lock (logs) captured = logs.ToArray();
    await File.WriteAllLinesAsync(Path.Combine(directory, "telegram.log"), captured.Select(line => line.Replace(telegram.SecretHex, "[redacted]", StringComparison.OrdinalIgnoreCase)), token);
    return (chat.StartsWith("МОСТ OK", StringComparison.Ordinal) && media.StartsWith("МОСТ OK", StringComparison.Ordinal) && additional.All(row => row.Result.StartsWith("МОСТ OK", StringComparison.Ordinal)), new { Chat = chat, Media = media, Additional = additional });
}));
await Task.WhenAll(tasks);
await File.WriteAllTextAsync(Path.Combine(directory, "result.json"), JsonSerializer.Serialize(results.OrderBy(r => r.Name), new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine("Report: " + directory);
return results.All(result => result.Passed) ? 0 : 1;

internal sealed record CheckResult(string Name, bool Passed, object Detail, long Milliseconds);
internal sealed class SubscriptionAgentHandler(string agent) : DelegatingHandler(new SocketsHttpHandler
    { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All, ConnectTimeout = TimeSpan.FromSeconds(10) })
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    { request.Headers.UserAgent.Clear();request.Headers.UserAgent.ParseAdd(agent);return base.SendAsync(request, token); }
}
